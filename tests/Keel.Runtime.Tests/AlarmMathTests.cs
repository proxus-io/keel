using Keel.Runtime.Alarms;

namespace Keel.Runtime.Tests;

/// <summary>The pure alarm evaluation: thresholds with deadband and on-delay, rate of change, no-data (wall clock and fleet), the scope cap,
/// the rule memory round trip, the NOTIFY codec and the command bodies.</summary>
public sealed class AlarmMathTests
{
    private static readonly Guid A = Guid.Parse("00000000-0000-4000-8000-00000000000a");
    private static readonly Guid B = Guid.Parse("00000000-0000-4000-8000-00000000000b");
    private const long M = 60_000;

    private static AlarmRuleDescriptor Rule(AlarmCondition condition, double? high = null, double? low = null, double deadband = 0,
        int onDelay = 0, int stale = 0, AlarmStaleReference reference = AlarmStaleReference.WallClock) => new()
        {
            Id = "M.R.X", Name = "X", EntityId = "M.R", Caption = "X", Condition = condition, High = high, Low = low, Deadband = deadband,
            OnDelaySeconds = onDelay, StaleSeconds = stale, StaleReference = reference, Member = 0, Scope = 1, ScopeEntityId = "M.S",
        };

    private static AlarmBucket Bucket(Guid scope, int minute, double? value) =>
        new(scope, minute * M, value, minute * M + 1_000, minute * M + 59_000);

    private static List<AlarmTransition> Run(AlarmRuleDescriptor rule, AlarmRuleState state, params AlarmBucket[] buckets) =>
        AlarmMath.Evaluate(rule, state, buckets, buckets.Length == 0 ? 0 : buckets.Min(b => b.StartMs),
            buckets.Length == 0 ? M : buckets.Max(b => b.StartMs) + M, 100, out _);

    [Fact]
    public void Above_RaisesAtBucketEnd_AndClearsOnlyPastTheDeadband()
    {
        var rule = Rule(AlarmCondition.Above, high: 10, deadband: 1);
        var state = new AlarmRuleState();
        var t = Run(rule, state, Bucket(A, 0, 9), Bucket(A, 1, 11), Bucket(A, 2, 9.5), Bucket(A, 3, 8.9));
        Assert.Equal([new AlarmTransition(A, true, 2 * M, 11), new AlarmTransition(A, false, 4 * M, 8.9)], t);
        Assert.Equal(4 * M, state.WatermarkMs);
    }

    [Fact]
    public void Below_And_OutsideRange_UseTheirLimits()
    {
        Assert.True(AlarmMath.Beyond(Rule(AlarmCondition.Below, low: 5), 4.9, false));
        Assert.False(AlarmMath.Beyond(Rule(AlarmCondition.Below, low: 5, deadband: 1), 5.5, false));
        Assert.True(AlarmMath.Beyond(Rule(AlarmCondition.Below, low: 5, deadband: 1), 5.5, true));
        var range = Rule(AlarmCondition.OutsideRange, high: 10, low: 0);
        Assert.True(AlarmMath.Beyond(range, -1, false));
        Assert.True(AlarmMath.Beyond(range, 11, false));
        Assert.False(AlarmMath.Beyond(range, 5, false));
    }

    [Fact]
    public void OnDelay_NeedsConsecutiveBuckets()
    {
        var rule = Rule(AlarmCondition.Above, high: 10, onDelay: 180);
        var state = new AlarmRuleState();
        // Two buckets, a gap (no bucket at minute 2), then three: the delay restarts after the gap.
        var t = Run(rule, state, Bucket(A, 0, 11), Bucket(A, 1, 11), Bucket(A, 3, 11), Bucket(A, 4, 11), Bucket(A, 5, 11));
        Assert.Equal([new AlarmTransition(A, true, 6 * M, 11)], t);
    }

    [Fact]
    public void RateOfChange_ComparesNeighbouringBucketsPerMinute()
    {
        var rule = Rule(AlarmCondition.RateOfChange, high: 5);
        var state = new AlarmRuleState();
        var t = Run(rule, state, Bucket(A, 0, 0), Bucket(A, 1, 2), Bucket(A, 2, 10), Bucket(A, 3, 11));
        Assert.Equal([new AlarmTransition(A, true, 3 * M, 10), new AlarmTransition(A, false, 4 * M, 11)], t);
    }

    [Fact]
    public void NoData_WallClock_RaisesAfterStale_AndClearsOnTheNextReading()
    {
        var rule = Rule(AlarmCondition.NoData, stale: 120);
        var state = new AlarmRuleState();
        var t = AlarmMath.Evaluate(rule, state, [Bucket(A, 0, 1)], 0, 10 * M, 100, out _);
        Assert.Equal([new AlarmTransition(A, true, 59_000 + 2 * M, null)], t);
        var back = AlarmMath.Evaluate(rule, state, [Bucket(A, 10, 1)], 10 * M, 11 * M, 100, out _);
        Assert.Equal([new AlarmTransition(A, false, 10 * M + 1_000, null)], back);
    }

    [Fact]
    public void NoData_Fleet_IgnoresAStoppedFeed_ButFindsASilentMember()
    {
        var rule = Rule(AlarmCondition.NoData, stale: 120, reference: AlarmStaleReference.Fleet);
        var state = new AlarmRuleState();
        // Both report until minute 2, then the whole feed stops: nobody is stale.
        Assert.Empty(AlarmMath.Evaluate(rule, state, [Bucket(A, 0, 1), Bucket(B, 0, 1), Bucket(A, 1, 1), Bucket(B, 1, 1)], 0, 20 * M, 100, out _));
        // B keeps reporting, A stays silent: A is stale relative to B.
        var buckets = Enumerable.Range(20, 6).Select(m => Bucket(B, m, 1)).ToArray();
        var t = AlarmMath.Evaluate(rule, state, buckets, 20 * M, 26 * M, 100, out _);
        Assert.Contains(new AlarmTransition(A, true, M + 59_000 + 2 * M, null), t);
        Assert.DoesNotContain(t, x => x.Scope == B);
    }

    [Fact]
    public void NewScopesBeyondTheCap_AreDropped()
    {
        var state = new AlarmRuleState();
        AlarmMath.Evaluate(Rule(AlarmCondition.Above, high: 1), state, [Bucket(A, 0, 5), Bucket(B, 0, 5)], 0, M, 1, out var dropped);
        Assert.Equal(1, dropped);
        Assert.Equal([A], state.Scopes.Keys);
    }

    [Fact]
    public void RuleState_RoundTrips_AndMalformedStateStartsFresh()
    {
        var state = new AlarmRuleState { WatermarkMs = 42, FleetHorizonMs = 41 };
        state.Scopes[A] = new AlarmRuleState.ScopeTrack { Active = true, PendingSinceMs = 3, LastValue = 1.5, LastBucketMs = 4, LastSeenMs = 5 };
        var copy = AlarmRuleState.Parse(state.ToJson());
        Assert.Equal(42, copy.WatermarkMs);
        Assert.Equal(41, copy.FleetHorizonMs);
        var t = copy.Scopes[A];
        Assert.True(t.Active);
        Assert.Equal((3L, 1.5, 4L, 5L), (t.PendingSinceMs, t.LastValue, t.LastBucketMs, t.LastSeenMs));
        foreach (var bad in new[] { "", "[]", "{\"v\":2}", "{\"v\":1,\"s\":{\"x\":[1]}}", "nonsense" })
            Assert.Null(AlarmRuleState.Parse(bad).WatermarkMs);
    }

    [Fact]
    public void LiveCodec_RoundTrips_SplitsLargeBatches_AndRejectsMalformedPayloads()
    {
        var tenant = Guid.CreateVersion7();
        var actor = Guid.CreateVersion7();
        var changes = Enumerable.Range(0, 300)
            .Select(i => new AlarmChange(tenant, Guid.CreateVersion7(), "Module.Entity.Rule" + i, AlarmEventKind.Raise, AlarmSeverity.Critical, actor))
            .ToList();
        var payloads = AlarmLiveCodec.Encode(changes);
        Assert.True(payloads.Count > 1);
        Assert.All(payloads, p => Assert.True(System.Text.Encoding.UTF8.GetByteCount(p) <= AlarmLiveCodec.MaxBytes));
        Assert.All(payloads, p => Assert.True(AlarmLiveCodec.IsAlarmPayload(p)));
        Assert.Equal(changes, payloads.SelectMany(p => AlarmLiveCodec.Decode(p)!));
        Assert.Null(AlarmLiveCodec.Decode("{\"alarm\":1,\"t\":\"x\"}"));
        Assert.Null(AlarmLiveCodec.Decode(payloads[0][..^2]));
        Assert.False(AlarmLiveCodec.IsAlarmPayload("{\"t\":\"" + tenant + "\"}"));
    }

    [Fact]
    public void CommandBodies_AreStrict()
    {
        Assert.Equal(new AlarmCommand(null, null), AlarmJson.Parse(""u8, false, false, 60));
        Assert.Equal(new AlarmCommand("hi", 30), AlarmJson.Parse("""{"comment":"  hi ","minutes":30}"""u8, false, true, 60));
        Assert.Throws<KeelQueryException>(() => AlarmJson.Parse("""{"minutes":61}"""u8, false, true, 60));
        Assert.Throws<KeelQueryException>(() => AlarmJson.Parse("""{"minutes":5}"""u8, false, false, 60));
        Assert.Throws<KeelQueryException>(() => AlarmJson.Parse("{}"u8, true, false, 60));
        Assert.Throws<KeelQueryException>(() => AlarmJson.Parse("""{"comment":"a","comment":"b"}"""u8, false, false, 60));
        Assert.Throws<KeelQueryException>(() => AlarmJson.Comment(new string('x', AlarmJson.MaxCommentLength + 1)));
    }
}
