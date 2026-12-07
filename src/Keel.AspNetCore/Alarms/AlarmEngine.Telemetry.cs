using System.Globalization;
using System.Text;
using Keel.Data.ClickHouse;
using Keel.Data.Postgres;
using Keel.Data.Postgres.Alarms;
using Keel.Metadata;
using Keel.Runtime.Alarms;
using Keel.Runtime.Sql;

namespace Keel.AspNetCore.Alarms;

public sealed partial class AlarmEngine
{
    /// <summary>Rows per ClickHouse statement (the window shrinks when more scope objects report).</summary>
    public const int MaxRowsPerQuery = 200_000;

    /// <summary>
    /// Telemetry rule: reads the rule's aggregate per scope object and bucket from the watermark up to now − <c>Lag</c> (complete buckets
    /// only) in windows of at most <c>MaxWindow</c>, for at most <c>MaxPass</c>, one aggregated statement per window under the tenant (explicit
    /// predicate and the ClickHouse row policy setting) and <c>max_execution_time</c>; the transitions of <see cref="AlarmMath"/> become
    /// raises and clears. A rule's first evaluation starts <c>InitialLookback</c> ago, so historic readings produce historic alarms.
    /// </summary>
    public async Task<AlarmPassResult> EvaluateTelemetryAsync(Guid tenant, AlarmRuleDescriptor rule, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (!rule.IsTelemetry || runtime.Registry.Find(rule.EntityId) is not { } entity || rule.Scope < 0) return new(true, 0, 0, 0, null);
        await using var session = OpenSystem(tenant, rule);
        if (!await PgAlarmStore.TryLockAsync(session, LockKey(tenant, rule), ct)) return AlarmPassResult.Busy;
        var state = AlarmRuleState.Parse(await PgAlarmStore.ReadRuleStateAsync(session, rule.Id, ct));
        var bucketMs = rule.BucketSeconds * 1000L;
        var nowMs = session.Now.ToUnixTimeMilliseconds();
        var target = AlarmMath.Align(nowMs - (long)Options.Lag.TotalMilliseconds, rule.BucketSeconds);
        var from = state.WatermarkMs ?? AlarmMath.Align(nowMs - (long)Options.InitialLookback.TotalMilliseconds, rule.BucketSeconds);
        var open = await PgAlarmStore.OpenOfRuleAsync(session, rule.Id, ct);
        var budget = Options.MaxInstancesPerTenant - await PgAlarmStore.CountOpenAsync(session, ct);
        var changes = new List<AlarmChange>();
        int raised = 0, cleared = 0, skipped = 0;
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        while (from < target && System.Diagnostics.Stopwatch.GetElapsedTime(started) < Options.MaxPass)
        {
            var scopes = Math.Max(1, state.Scopes.Count);
            var span = Math.Max(bucketMs, Math.Min((long)Options.MaxWindow.TotalMilliseconds, MaxRowsPerQuery / scopes * bucketMs));
            var to = Math.Min(target, from + span / bucketMs * bucketMs);
            var (buckets, complete) = await ReadBucketsAsync(entity, rule, tenant, from, to, ct);
            if (!complete)
            {
                // Too many rows: evaluate up to the last (possibly cut) bucket; a single oversized bucket is skipped.
                var last = buckets.Count == 0 ? to : buckets[^1].StartMs;
                to = last > from ? last : Math.Min(target, from + bucketMs);
                buckets = [.. buckets.Where(b => b.StartMs < to)];
            }
            var transitions = AlarmMath.Evaluate(rule, state, buckets, from, to, Options.MaxScopesPerRule, out var dropped);
            transitions = await WorkingTimeAsync(tenant, rule, state, transitions, ct);
            skipped += dropped;
            var names = await ScopeNamesAsync(session, rule, transitions, open, ct);
            foreach (var t in transitions)
            {
                var at = DateTimeOffset.FromUnixTimeMilliseconds(t.AtMs);
                var current = open.GetValueOrDefault(t.Scope);
                if (t.Raise)
                {
                    if (current is null && budget <= 0)
                    {
                        skipped++;
                        continue;
                    }
                    var raise = new AlarmRaise(t.Scope, at, t.Value, names.GetValueOrDefault(t.Scope), null);
                    if (await PgAlarmStore.RaiseAsync(session, rule, raise, current, ct) is not { } r) continue;
                    if (current is null) budget--;
                    open[t.Scope] = r.Alarm;
                    changes.Add(r.Change);
                    raised++;
                }
                else if (current is not null)
                {
                    var c = await PgAlarmStore.ClearAsync(session, current, at, t.Value, ct);
                    if (c.Count == 0) continue;
                    changes.AddRange(c);
                    cleared++;
                    if (current.State == AlarmState.Acknowledged) open.Remove(t.Scope);
                    else open[t.Scope] = current with { State = AlarmState.Cleared, ClearedAt = at };
                }
            }
            from = to;
        }
        await PgAlarmStore.WriteRuleStateAsync(session, rule.Id,
            state.WatermarkMs is { } w ? DateTimeOffset.FromUnixTimeMilliseconds(w) : null, state.ToJson(), ct);
        await CommitAsync(session, changes, ct);
        return new(true, raised, cleared, skipped, state.WatermarkMs);
    }

    /// <summary>Display texts of the scope objects that are raised and have no open alarm yet (one load per chunk).</summary>
    private async Task<Dictionary<Guid, string?>> ScopeNamesAsync(KeelSession session, AlarmRuleDescriptor rule, List<AlarmTransition> transitions,
        Dictionary<Guid, AlarmInstance> open, CancellationToken ct)
    {
        var names = new Dictionary<Guid, string?>();
        var wanted = transitions.Where(t => t.Raise && !open.ContainsKey(t.Scope)).Select(t => t.Scope).Distinct().ToList();
        if (wanted.Count == 0 || runtime.Registry.Find(rule.ScopeEntityId) is not { Kind: EntityKind.Entity } scope) return names;
        foreach (var chunk in wanted.Chunk(LoadChunk))
            foreach (var e in await session.LoadManyAsync(scope, new SessionLoad { Ids = chunk, Take = chunk.Length }, ct))
                names[e.Key] = DisplayText(scope, PgAlarmStore.Values(e));
        return names;
    }

    /// <summary>The aggregated buckets of [<paramref name="fromMs"/>, <paramref name="toMs"/>) ordered by start, then scope; complete is false
    /// when the row limit was reached.</summary>
    private async Task<(List<AlarmBucket> Buckets, bool Complete)> ReadBucketsAsync(EntityDescriptor entity, AlarmRuleDescriptor rule, Guid tenant,
        long fromMs, long toMs, CancellationToken ct)
    {
        var sql = BucketSql(entity, rule, tenant, fromMs, toMs, MaxRowsPerQuery);
        var timeout = Math.Max(1, (int)Math.Ceiling(Options.QueryTimeout.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        string text;
        try
        {
            text = await runtime.ClickHouse.Client.QueryScalarAsync(sql, ct, ClickHouseTenantPolicy.Setting(tenant),
                new("max_execution_time", timeout), new("timeout_overflow_mode", "throw"));
        }
        catch (ClickHouseException ex) when (ex.Code == 60) // UNKNOWN_TABLE: telemetry not provisioned yet
        {
            return ([], true);
        }
        var buckets = new List<AlarmBucket>();
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var f = line.Split('\t');
            if (f.Length != 5 || !Guid.TryParse(f[0], CultureInfo.InvariantCulture, out var scope)) continue;
            buckets.Add(new AlarmBucket(scope, Long(f[1]), Number(f[2]), Long(f[3]), Long(f[4])));
        }
        return (buckets, buckets.Count < MaxRowsPerQuery);
    }

    /// <summary>The bucket statement (all identifiers quoted from the model; numbers and the tenant id formatted invariantly).</summary>
    public static string BucketSql(EntityDescriptor entity, AlarmRuleDescriptor rule, Guid tenant, long fromMs, long toMs, int limit)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(rule);
        var d = ClickHouseDialect.Instance;
        var inv = CultureInfo.InvariantCulture;
        var time = d.Quote(entity.Members[entity.TimeIndex].Column);
        var scope = d.Quote(entity.Members[rule.Scope].Column);
        var bucket = (rule.BucketSeconds * 1000L).ToString(inv);
        string value;
        if (rule.Member < 0) value = "toFloat64(count())";
        else
        {
            var m = "toFloat64(" + d.Quote(entity.Members[rule.Member].Column) + ")";
            value = rule.Aggregate switch
            {
                TrendAggregate.Min => "min(" + m + ")",
                TrendAggregate.Max => "max(" + m + ")",
                TrendAggregate.Sum => "sum(" + m + ")",
                TrendAggregate.Count => "toFloat64(count(" + m + "))",
                TrendAggregate.Last => "argMax(" + m + ", " + time + ")",
                _ => "avg(" + m + ")",
            };
        }
        var sb = new StringBuilder();
        sb.Append("SELECT toString(").Append(scope).Append("), intDiv(toUnixTimestamp64Milli(").Append(time).Append("), ").Append(bucket)
            .Append(") * ").Append(bucket).Append(" AS b, ").Append(value).Append(", toUnixTimestamp64Milli(min(").Append(time)
            .Append(")), toUnixTimestamp64Milli(max(").Append(time).Append("))\nFROM ").Append(ClickHouseDdl.TableName(entity))
            .Append("\nWHERE tenant_id = toUUID('").Append(tenant.ToString("D")).Append("') AND ").Append(time)
            .Append(" >= fromUnixTimestamp64Milli(toInt64(").Append(fromMs.ToString(inv)).Append(")) AND ").Append(time)
            .Append(" < fromUnixTimestamp64Milli(toInt64(").Append(toMs.ToString(inv)).Append("))");
        if (entity.Members[rule.Scope].IsNullable) sb.Append(" AND ").Append(scope).Append(" IS NOT NULL");
        if (rule.Member >= 0 && entity.Members[rule.Member].IsNullable) sb.Append(" AND ").Append(d.Quote(entity.Members[rule.Member].Column)).Append(" IS NOT NULL");
        sb.Append("\nGROUP BY ").Append(scope).Append(", b ORDER BY b, ").Append(scope).Append(" LIMIT ").Append(limit.ToString(inv));
        return sb.ToString();
    }

    private static long Long(string text) => long.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);

    private static double? Number(string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) ? v : null;
}
