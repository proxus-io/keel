using Keel.Metadata;

namespace Keel.Runtime.Alarms;

/// <summary>One aggregated bucket of one scope object: the rule's aggregate of the member and the first / last sample times.</summary>
public readonly record struct AlarmBucket(Guid Scope, long StartMs, double? Value, long FirstSampleMs, long LastSampleMs);

/// <summary>A raise (<see cref="Raise"/> true) or clear of the condition of one scope object, at an event time.</summary>
public readonly record struct AlarmTransition(Guid Scope, bool Raise, long AtMs, double? Value);

/// <summary>
/// The evaluation of telemetry alarm rules over aggregated buckets (pure, deterministic; event time, never wall-clock reads):
/// <list type="bullet">
/// <item><b>Threshold</b> (Above, Below, OutsideRange): a bucket is "in alarm" when its aggregate is beyond the limit; once raised the
/// limit moves inward by the deadband (hysteresis), so values hovering at the limit do not chatter. The condition must hold for
/// <c>OnDelaySeconds</c> over consecutive buckets (a bucket without readings restarts the delay) before the alarm is raised (at the end of
/// the confirming bucket); it clears at the end of the first bucket back inside.</item>
/// <item><b>RateOfChange</b>: the change of the aggregate between buckets, per minute, compared with <c>High</c> in either direction
/// (with deadband and on-delay as above); buckets more than ten bucket lengths apart are not compared.</item>
/// <item><b>NoData</b>: a scope object is stale once the reference clock (the bucket end, or the newest reading of any object of the
/// tenant for <see cref="AlarmStaleReference.Fleet"/>) is more than <c>StaleSeconds</c> past its last reading; raised at last reading +
/// StaleSeconds, cleared at its first reading again. Only objects that reported at least once are watched.</item>
/// </list>
/// </summary>
public static class AlarmMath
{
    /// <summary>
    /// Applies the buckets of the window [<paramref name="fromMs"/>, <paramref name="toMs"/>) (ordered by start, then scope) to
    /// <paramref name="state"/> and returns the transitions in event-time order. New scope objects beyond <paramref name="maxScopes"/> are
    /// ignored (and counted in <paramref name="dropped"/>).
    /// </summary>
    public static List<AlarmTransition> Evaluate(AlarmRuleDescriptor rule, AlarmRuleState state, IReadOnlyList<AlarmBucket> buckets,
        long fromMs, long toMs, int maxScopes, out int dropped)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(buckets);
        dropped = 0;
        var result = rule.Condition == AlarmCondition.NoData
            ? NoData(rule, state, buckets, fromMs, toMs, maxScopes, ref dropped)
            : Threshold(rule, state, buckets, maxScopes, ref dropped);
        state.WatermarkMs = toMs;
        return result;
    }

    private static List<AlarmTransition> Threshold(AlarmRuleDescriptor rule, AlarmRuleState state, IReadOnlyList<AlarmBucket> buckets,
        int maxScopes, ref int dropped)
    {
        var result = new List<AlarmTransition>();
        var bucketMs = rule.BucketSeconds * 1000L;
        var delayMs = rule.OnDelaySeconds * 1000L;
        foreach (var b in buckets)
        {
            if (b.Value is not { } value || double.IsNaN(value) || double.IsInfinity(value)) continue;
            if (Track(state, b.Scope, maxScopes, ref dropped) is not { } t) continue;
            var end = b.StartMs + bucketMs;
            var consecutive = t.LastBucketMs == b.StartMs - bucketMs;
            bool? inAlarm;
            if (rule.Condition == AlarmCondition.RateOfChange)
            {
                inAlarm = t.LastValue is { } last && t.LastBucketMs is { } lastStart && b.StartMs > lastStart
                    && b.StartMs - lastStart <= 10 * bucketMs
                    ? Beyond(rule, Math.Abs((value - last) / ((b.StartMs - lastStart) / 60_000.0)), t.Active)
                    : null;
            }
            else inAlarm = Beyond(rule, value, t.Active);
            t.LastValue = value;
            t.LastBucketMs = b.StartMs;
            t.LastSeenMs = Math.Max(t.LastSeenMs ?? long.MinValue, b.LastSampleMs);
            if (inAlarm is not { } alarm) continue;
            if (!alarm)
            {
                t.PendingSinceMs = null;
                if (t.Active)
                {
                    t.Active = false;
                    result.Add(new AlarmTransition(b.Scope, false, end, value));
                }
                continue;
            }
            if (t.Active) continue;
            if (t.PendingSinceMs is null || !consecutive) t.PendingSinceMs = b.StartMs;
            if (end - t.PendingSinceMs.Value < Math.Max(delayMs, 0)) continue;
            t.Active = true;
            t.PendingSinceMs = null;
            result.Add(new AlarmTransition(b.Scope, true, end, value));
        }
        return result;
    }

    /// <summary>Is <paramref name="value"/> beyond the rule's limits (moved inward by the deadband while <paramref name="active"/>)?</summary>
    public static bool Beyond(AlarmRuleDescriptor rule, double value, bool active)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var db = active ? rule.Deadband : 0;
        return rule.Condition switch
        {
            AlarmCondition.Above or AlarmCondition.RateOfChange => rule.High is { } h && value > h - db,
            AlarmCondition.Below => rule.Low is { } l && value < l + db,
            AlarmCondition.OutsideRange => (rule.High is { } hi && value > hi - db) || (rule.Low is { } lo && value < lo + db),
            _ => false,
        };
    }

    private static List<AlarmTransition> NoData(AlarmRuleDescriptor rule, AlarmRuleState state, IReadOnlyList<AlarmBucket> buckets,
        long fromMs, long toMs, int maxScopes, ref int dropped)
    {
        var result = new List<AlarmTransition>();
        var bucketMs = rule.BucketSeconds * 1000L;
        var staleMs = rule.StaleSeconds * 1000L;
        var fleet = rule.StaleReference == AlarmStaleReference.Fleet;
        var i = 0;
        for (var start = fromMs; start < toMs; start += bucketMs)
        {
            var end = Math.Min(start + bucketMs, toMs);
            var fleetBefore = state.FleetHorizonMs;
            for (; i < buckets.Count && buckets[i].StartMs < end; i++)
            {
                var b = buckets[i];
                if (b.StartMs < start) continue; // out of order: ignored
                if (Track(state, b.Scope, maxScopes, ref dropped) is not { } t) continue;
                if (t.LastSeenMs is { } previous && b.FirstSampleMs > previous)
                {
                    // Silence that ended inside this bucket: clear an active alarm, or record a stale period the bucket grid did not see.
                    var reference = fleet ? fleetBefore ?? previous : b.FirstSampleMs;
                    if (t.Active)
                    {
                        t.Active = false;
                        result.Add(new AlarmTransition(b.Scope, false, b.FirstSampleMs, null));
                    }
                    else if (b.FirstSampleMs - previous > staleMs && reference - previous > staleMs)
                    {
                        result.Add(new AlarmTransition(b.Scope, true, previous + staleMs, null));
                        result.Add(new AlarmTransition(b.Scope, false, b.FirstSampleMs, null));
                    }
                }
                t.LastSeenMs = Math.Max(t.LastSeenMs ?? long.MinValue, b.LastSampleMs);
                state.FleetHorizonMs = Math.Max(state.FleetHorizonMs ?? long.MinValue, b.LastSampleMs);
            }
            var horizon = fleet ? state.FleetHorizonMs : end;
            if (horizon is not { } now) continue;
            foreach (var (scope, t) in state.Scopes.OrderBy(kv => kv.Key))
            {
                if (t.Active || t.LastSeenMs is not { } seen || now - seen <= staleMs) continue;
                t.Active = true;
                result.Add(new AlarmTransition(scope, true, seen + staleMs, null));
            }
        }
        result.Sort(static (a, b) => a.AtMs != b.AtMs ? a.AtMs.CompareTo(b.AtMs) : a.Scope.CompareTo(b.Scope));
        return result;
    }

    private static AlarmRuleState.ScopeTrack? Track(AlarmRuleState state, Guid scope, int maxScopes, ref int dropped)
    {
        if (state.Scopes.TryGetValue(scope, out var t)) return t;
        if (state.Scopes.Count >= maxScopes)
        {
            dropped++;
            return null;
        }
        return state.Scopes[scope] = new AlarmRuleState.ScopeTrack();
    }

    /// <summary>The bucket-aligned start of <paramref name="ms"/> (floor).</summary>
    public static long Align(long ms, int bucketSeconds)
    {
        var size = bucketSeconds * 1000L;
        return ms >= 0 ? ms / size * size : -((-ms + size - 1) / size * size);
    }
}
