using System.Buffers;
using System.Diagnostics;
using System.Text;
using Keel.AspNetCore.Live;
using Keel.Criteria;
using Keel.Runtime.Live;
using Keel.Runtime.Query;
using Keel.Runtime.Security;
using Keel.Security;
using Sample.Telemetry;
using static Keel.Security.Operations;

namespace Keel.AspNetCore.Tests;

/// <summary>
/// Opt-in micro benchmark (<c>KEEL_BENCH_TELEMETRY_LIVE=1</c>, bench/RESULTS.md §10): what live telemetry adds to one ingest of 100
/// rows — the parse/validate/encode work of ingest itself for scale, the hook with no subscriber, and the hand-off plus fan-out (drain +
/// tick: permissions, filter, coalescing, frames) with 100 subscribers (half of them with a row-level read predicate).
/// </summary>
public sealed class TelemetryLiveBench(ITestOutputHelper output)
{
    private const int Rows = 100, Runs = 2000, Warmup = 200;

    [Fact]
    public void IngestOverhead_With0And100Subscribers()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("KEEL_BENCH_TELEMETRY_LIVE") == "1", "Set KEEL_BENCH_TELEMETRY_LIVE=1 to measure.");
        var registry = ApiFixture.Registry;
        var engine = new SecurityEngine(registry,
        [
            RoleDefinition.Create("Op", PermissionPolicy.DenyAllByDefault).Allow(SensorReading.EntityId, Read | Create).Build(),
            RoleDefinition.Create("Row", PermissionPolicy.DenyAllByDefault).Allow(SensorReading.EntityId, Read)
                .DenyObjects(SensorReading.EntityId, Crit.Eq(SensorReading.Fields.Quality, Operand.Of(13)), Read).Build(),
        ]);
        var tenant = Guid.CreateVersion7();
        var entity = SensorReading.Descriptor;
        var now = DateTimeOffset.UtcNow;
        var devices = Enumerable.Range(0, 10).Select(_ => Guid.CreateVersion7()).ToArray();
        var json = Encoding.UTF8.GetBytes("[" + string.Join(',', Enumerable.Range(0, Rows).Select(i =>
            $$"""{"deviceId":"{{devices[i % 10]}}","metric":"temperature","value":{{20 + i % 7}}.5,"quality":192,"timestamp":"{{now:O}}"}""")) + "]");
        var opUser = new CurrentUser(Guid.CreateVersion7(), tenant, "op", ["Op"]);
        var context = new CriteriaContext(opUser.UserId, tenant, now);
        var permissions = engine.For(opUser).For(entity);
        var parsed = new List<TypedValue[]>();

        var ingest = Measure(() =>
        {
            var buffer = new ArrayBufferWriter<byte>(16 * 1024);
            Keel.Data.ClickHouse.TelemetryIngest.Encode(json, entity, permissions, context, buffer);
        });
        // The rows the hook receives (the same values ingest validated).
        foreach (var d in Enumerable.Range(0, Rows))
        {
            var row = new TypedValue[entity.Members.Count];
            for (var i = 0; i < row.Length; i++) row[i] = TypedValue.Null(entity.Members[i].DataType);
            row[entity.FindMember("DeviceId")!.Index] = TypedValue.Guid(devices[d % 10]);
            row[entity.FindMember("Metric")!.Index] = TypedValue.String("temperature");
            row[entity.FindMember("Value")!.Index] = TypedValue.Double(20 + d % 7);
            row[entity.FindMember("Quality")!.Index] = TypedValue.Int32(192);
            row[entity.TimeIndex] = TypedValue.DateTime(now);
            parsed.Add(row);
        }

        var bus = new LiveHub(new KeelLiveOptions(), registry).Telemetry;
        var none = Measure(() =>
        {
            if (bus.Wants(tenant, entity.Id)) bus.Offer(new TelemetryLiveRows(tenant, entity, parsed));
        });

        var (mixed, hookMixed) = FanOut(registry, engine, tenant, now, parsed, s => s % 2 == 0 ? "Op" : "Row");
        var (plain, _) = FanOut(registry, engine, tenant, now, parsed, _ => "Op");

        output.WriteLine($"ingest parse+encode ({Rows} rows): p50 {ingest.P50:F1} µs, p95 {ingest.P95:F1} µs");
        output.WriteLine($"hook, 0 subscribers: p50 {none.P50:F3} µs, p95 {none.P95:F3} µs");
        output.WriteLine($"hook on the ingest request, 100 subscribers: p50 {hookMixed.P50:F3} µs, p95 {hookMixed.P95:F3} µs");
        output.WriteLine($"fan-out (drain + tick, loop thread), 100 subscribers, half row-level: p50 {mixed.P50:F1} µs, p95 {mixed.P95:F1} µs");
        output.WriteLine($"fan-out (drain + tick, loop thread), 100 subscribers, no row-level: p50 {plain.P50:F1} µs, p95 {plain.P95:F1} µs");
    }

    /// <summary>100 subscribers (roles by index) of Value split by device: the fan-out of one batch, and the request-side hook.</summary>
    private static ((double P50, double P95) FanOut, (double P50, double P95) Hook) FanOut(Keel.Metadata.ModelRegistry registry,
        SecurityEngine engine, Guid tenant, DateTimeOffset now, List<TypedValue[]> parsed, Func<int, string> role)
    {
        var entity = SensorReading.Descriptor;
        // Frames pile up in the streams' queues (no reader): the queues hold every run.
        var hub = new LiveHub(new KeelLiveOptions { MaxConnectionsPerUser = 1000, TelemetryQueueCapacity = 1_000_000 }, registry);
        var bus = hub.Telemetry;
        for (var s = 0; s < 100; s++)
        {
            var user = new CurrentUser(Guid.CreateVersion7(), tenant, "u", [role(s)]);
            var stream = hub.TryAdd(user, engine.For(user), out _)!;
            var item = new TelemetrySubscriptionItem { Key = "k", Entity = entity.Id, Fields = ["Value"], SplitBy = "DeviceId", MaxHz = 10 };
            var (interest, reason) = TelemetrySubscriptions.Compile(stream, item, registry, engine.For(user), new CriteriaContext(user.UserId, tenant, now), null);
            bus.Replace(stream, [interest ?? throw new InvalidOperationException(reason)]);
        }
        var tick = now;
        var fanOut = Measure(() =>
        {
            if (bus.Wants(tenant, entity.Id)) bus.Offer(new TelemetryLiveRows(tenant, entity, parsed));
            tick = tick.AddMilliseconds(100);
            bus.Drain(tick);
            bus.Tick(tick);
        });
        // What the ingest request itself pays: the lookup and the enqueue (drained outside the timing).
        var hook = Measure(() =>
        {
            if (bus.Wants(tenant, entity.Id)) bus.Offer(new TelemetryLiveRows(tenant, entity, parsed));
        }, after: () => bus.Drain(tick));
        Assert.Equal(100, bus.Count);
        return (fanOut, hook);
    }

    private static (double P50, double P95) Measure(Action action, Action? after = null)
    {
        for (var i = 0; i < Warmup; i++) { action(); after?.Invoke(); }
        var samples = new double[Runs];
        for (var i = 0; i < Runs; i++)
        {
            var start = Stopwatch.GetTimestamp();
            action();
            samples[i] = Stopwatch.GetElapsedTime(start).TotalMicroseconds;
            after?.Invoke();
        }
        Array.Sort(samples);
        return (samples[Runs / 2], samples[(int)(Runs * 0.95)]);
    }
}
