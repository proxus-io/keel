using System.Text.Json;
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
/// Live telemetry without a host: subscription compilation (rights, numeric fields, filters, object series), the bus (index per tenant
/// and entity, row-level filtering in memory, split-by keys, tenant isolation, overflow ⇒ gap, row backlog ⇒ gap, identical items keep
/// their sequence) and the relay codec (round trip, size split, oversize ⇒ null). The coalescer has its own tests
/// (<see cref="TelemetryCoalescerTests"/>).
/// </summary>
public sealed class TelemetryLiveTests
{
    private const string Watcher = "LiveWatcher", Blind = "LiveQualityBlind", Operator = "LiveOperator";
    private static readonly Guid HiddenDevice = Guid.Parse("0d0d0d0d-0000-4000-8000-00000000d1d1");
    private static readonly SecurityEngine Engine = new(ApiFixture.Registry,
    [
        .. Keel.Generated.KeelModules.All.SelectMany(m => m.Roles),
        RoleDefinition.Create(Watcher, PermissionPolicy.DenyAllByDefault)
            .Allow(Device.EntityId, Read | Navigate)
            .Allow(SensorReading.EntityId, Read | Navigate)
            .DenyObjects(SensorReading.EntityId, Crit.Eq(SensorReading.Fields.DeviceId, Operand.Of(HiddenDevice)), Read)
            .Build(),
        RoleDefinition.Create(Blind, PermissionPolicy.DenyAllByDefault)
            .Allow(SensorReading.EntityId, Read | Navigate)
            .DenyMembers(SensorReading.EntityId, Read, SensorReading.Fields.Quality)
            .Build(),
        RoleDefinition.Create(Operator, PermissionPolicy.DenyAllByDefault)
            .Allow(Device.EntityId, Read | Navigate)
            .Allow(SensorReading.EntityId, Read | Navigate)
            .Build(),
    ]);
    private static readonly Guid TenantA = Guid.CreateVersion7(), TenantB = Guid.CreateVersion7();
    private static readonly DateTimeOffset T0 = new(2026, 12, 7, 10, 0, 0, TimeSpan.Zero);

    private static LiveHub Hub(int frames = 64, int rows = 100_000) =>
        new(new KeelLiveOptions { TelemetryQueueCapacity = frames, TelemetryQueuedRows = rows }, ApiFixture.Registry);

    private static (LiveSubscription Stream, CurrentUser User) Open(LiveHub hub, Guid tenant, string role)
    {
        var user = new CurrentUser(Guid.CreateVersion7(), tenant, "u", [role]);
        return (hub.TryAdd(user, Engine.For(user), out _)!, user);
    }

    private static TelemetrySubscriptionItem Item(string key, string entity = SensorReading.EntityId, string[]? fields = null,
        string? splitBy = null, string? filter = null, bool window = false, Guid[]? ids = null) =>
        new() { Key = key, Entity = entity, Fields = fields ?? ["Value"], SplitBy = splitBy, Filter = filter, Window = window, Ids = ids, MaxHz = 10 };

    private static (TelemetryInterest? Interest, string? Reason) Compile(LiveSubscription stream, CurrentUser user, TelemetrySubscriptionItem item,
        IReadOnlySet<Guid>? ids = null) =>
        TelemetrySubscriptions.Compile(stream, item, ApiFixture.Registry, Engine.For(user), new CriteriaContext(user.UserId, user.TenantId, T0), ids);

    private static TelemetryInterest Accept(LiveHub hub, LiveSubscription stream, CurrentUser user, params TelemetrySubscriptionItem[] items)
    {
        var interests = items.Select(i => Compile(stream, user, i)).Select(c => c.Interest ?? throw new InvalidOperationException(c.Reason)).ToList();
        hub.Telemetry.Replace(stream, interests);
        return interests[0];
    }

    private static TypedValue[] Row(Guid device, string metric, double value, DateTimeOffset at, int quality = 192)
    {
        var e = SensorReading.Descriptor;
        var row = new TypedValue[e.Members.Count];
        for (var i = 0; i < row.Length; i++) row[i] = TypedValue.Null(e.Members[i].DataType);
        row[e.FindMember("DeviceId")!.Index] = TypedValue.Guid(device);
        row[e.FindMember("Metric")!.Index] = TypedValue.String(metric);
        row[e.FindMember("Value")!.Index] = TypedValue.Double(value);
        row[e.FindMember("Quality")!.Index] = TypedValue.Int32(quality);
        row[e.TimeIndex] = TypedValue.DateTime(at);
        return row;
    }

    private static TelemetryLiveRows Rows(Guid tenant, params TypedValue[][] rows) => new(tenant, SensorReading.Descriptor, rows);

    private static void Pump(LiveHub hub, DateTimeOffset now)
    {
        hub.Telemetry.Drain(now);
        hub.Telemetry.Tick(now);
    }

    private static List<(string Event, JsonElement Data)> Events(LiveSubscription stream)
    {
        var list = new List<(string, JsonElement)>();
        while (stream.TryRead(out var m)) list.Add((m.Event, JsonDocument.Parse(m.Data).RootElement.Clone()));
        return list;
    }

    [Fact]
    public void Compile_ChecksRightsFieldsAndFilters()
    {
        var hub = Hub();
        var (blind, blindUser) = Open(hub, TenantA, Blind);
        Assert.Equal("Unknown or unreadable field 'Quality'.", Compile(blind, blindUser, Item("q", fields: ["Quality"])).Reason);
        Assert.NotNull(Compile(blind, blindUser, Item("v")).Interest);
        Assert.Equal("Field 'Metric' is not numeric.", Compile(blind, blindUser, Item("m", fields: ["Metric"])).Reason);
        Assert.Equal("Unknown or unreadable field 'Timestamp'.", Compile(blind, blindUser, Item("t", fields: ["Timestamp"])).Reason);
        Assert.StartsWith("Unknown or unreadable split-by", Compile(blind, blindUser, Item("s", splitBy: "Quality")).Reason);
        // The filter runs in user mode: an unreadable member is the same 400 reason as in a query; object sets are not evaluable live.
        Assert.StartsWith("Filter:", Compile(blind, blindUser, Item("f", filter: """{"field":"Quality","op":"eq","value":1}""")).Reason);
        Assert.StartsWith("Filter:", Compile(blind, blindUser, Item("f", filter: """{"inSet":"Anything"}""")).Reason);
        Assert.NotNull(Compile(blind, blindUser, Item("f", filter: """{"field":"Metric","op":"eq","value":"temperature"}""")).Interest);

        var (viewer, viewerUser) = Open(hub, TenantA, SampleRoles.Viewer); // telemetry denied
        Assert.Equal("Unknown or unreadable entity.", Compile(viewer, viewerUser, Item("v")).Reason);
        Assert.Equal("Unknown or unreadable entity.", Compile(viewer, viewerUser, Item("v", entity: "No.Such")).Reason);
    }

    [Fact]
    public void Bus_DoesNothingWithoutSubscribers_AndIsolatesTenants()
    {
        var hub = Hub();
        Assert.False(hub.Telemetry.Wants(TenantA, SensorReading.EntityId));
        Assert.False(hub.Telemetry.Offer(Rows(TenantA, Row(Guid.NewGuid(), "temperature", 1, T0))));
        var (a, ua) = Open(hub, TenantA, Operator);
        Accept(hub, a, ua, Item("k"));
        Assert.True(hub.Telemetry.Wants(TenantA, SensorReading.EntityId));
        Assert.False(hub.Telemetry.Wants(TenantB, SensorReading.EntityId));
        Assert.False(hub.Telemetry.Offer(Rows(TenantB, Row(Guid.NewGuid(), "temperature", 99, T0))));
        Assert.True(hub.Telemetry.Offer(Rows(TenantA, Row(Guid.NewGuid(), "temperature", 1, T0))));
        Pump(hub, T0);
        var frame = Assert.Single(Events(a));
        Assert.Equal("telemetry", frame.Event);
        Assert.Equal(1, frame.Data.GetProperty("values").GetProperty("Value")[0].GetDouble());
        a.Dispose();
        Assert.False(hub.Telemetry.Wants(TenantA, SensorReading.EntityId));
    }

    [Fact]
    public void Bus_AppliesRowLevelPermissions_FiltersAndSplitBy()
    {
        var hub = Hub();
        var (w, uw) = Open(hub, TenantA, Watcher);
        var (o, uo) = Open(hub, TenantA, Operator);
        Accept(hub, w, uw, Item("w", splitBy: "DeviceId"));
        Accept(hub, o, uo, Item("o", splitBy: "DeviceId", filter: """{"field":"Metric","op":"eq","value":"temperature"}"""));
        var visible = Guid.NewGuid();
        hub.Telemetry.Offer(Rows(TenantA, Row(HiddenDevice, "temperature", 5, T0), Row(visible, "temperature", 6, T0), Row(visible, "humidity", 7, T0.AddSeconds(1))));
        Pump(hub, T0);
        var watcher = Assert.Single(Events(w)).Data.GetProperty("values");
        Assert.Equal([$"Value|{visible:D}"], watcher.EnumerateObject().Select(p => p.Name));
        Assert.Equal(7, watcher.GetProperty($"Value|{visible:D}")[0].GetDouble()); // last of the tick
        var op = Assert.Single(Events(o)).Data.GetProperty("values");
        Assert.Equal(5, op.GetProperty($"Value|{HiddenDevice:D}")[0].GetDouble());
        Assert.Equal(6, op.GetProperty($"Value|{visible:D}")[0].GetDouble()); // humidity filtered out
    }

    [Fact]
    public void ObjectSeries_UseTheReadableIdsAndTheSeriesTag()
    {
        var hub = Hub();
        var (o, uo) = Open(hub, TenantA, Operator);
        Guid mine = Guid.NewGuid(), other = Guid.NewGuid();
        Assert.Equal("None of the objects is readable.", Compile(o, uo, Item("s", Device.EntityId, ["Temperature"], ids: [mine]), new HashSet<Guid>()).Reason);
        Assert.StartsWith("'filter' and 'splitBy'", Compile(o, uo, Item("s", Device.EntityId, ["Temperature"], splitBy: "Metric", ids: [mine]), new HashSet<Guid> { mine }).Reason);
        Assert.Equal("Unknown series 'Nope'.", Compile(o, uo, Item("s", Device.EntityId, ["Nope"], ids: [mine]), new HashSet<Guid> { mine }).Reason);
        var interest = Compile(o, uo, Item("s", Device.EntityId, ["Temperature"], ids: [mine, other]), new HashSet<Guid> { mine }).Interest!;
        hub.Telemetry.Replace(o, [interest]);
        hub.Telemetry.Offer(Rows(TenantA, Row(mine, "temperature", 20, T0), Row(mine, "humidity", 50, T0), Row(other, "temperature", 30, T0)));
        Pump(hub, T0);
        var values = Assert.Single(Events(o)).Data.GetProperty("values");
        Assert.Equal([$"Temperature|{mine:D}"], values.EnumerateObject().Select(p => p.Name));
    }

    [Fact]
    public void FullQueue_DropsFrames_ThenSendsOneGapFromTheLastDeliveredTime()
    {
        var hub = Hub(frames: 2);
        var (o, uo) = Open(hub, TenantA, Operator);
        Accept(hub, o, uo, Item("k"));
        var device = Guid.NewGuid();
        for (var i = 0; i < 5; i++)
        {
            var at = T0.AddSeconds(i);
            hub.Telemetry.Offer(Rows(TenantA, Row(device, "temperature", i, at)));
            Pump(hub, at);
        }
        var first = Events(o);
        Assert.Equal(["telemetry", "telemetry"], first.Select(e => e.Event));
        Assert.Equal([1L, 2L], first.Select(e => e.Data.GetProperty("seq").GetInt64()));
        hub.Telemetry.Offer(Rows(TenantA, Row(device, "temperature", 9, T0.AddSeconds(9))));
        Pump(hub, T0.AddSeconds(9));
        var next = Events(o);
        Assert.Equal(["gap", "telemetry"], next.Select(e => e.Event));
        Assert.Equal(T0.AddSeconds(1).ToUnixTimeMilliseconds(), next[0].Data.GetProperty("from").GetInt64());
        Assert.Equal("k", next[0].Data.GetProperty("key").GetString());
        Assert.Equal(9, next[1].Data.GetProperty("values").GetProperty("Value")[0].GetDouble());
    }

    [Fact]
    public void RowBacklog_DropsRows_AndMarksAGap_AndEntityEventsKeepTheirQueue()
    {
        var hub = Hub(rows: 2);
        var (o, uo) = Open(hub, TenantA, Operator);
        Accept(hub, o, uo, Item("k"));
        var device = Guid.NewGuid();
        Assert.True(hub.Telemetry.Offer(Rows(TenantA, Row(device, "temperature", 1, T0), Row(device, "temperature", 2, T0))));
        Assert.False(hub.Telemetry.Offer(Rows(TenantA, Row(device, "temperature", 3, T0.AddSeconds(1)))));
        Pump(hub, T0);
        var events = Events(o);
        Assert.Equal(["gap", "telemetry"], events.Select(e => e.Event));
        Assert.Equal(T0.AddSeconds(1).ToUnixTimeMilliseconds(), events[0].Data.GetProperty("from").GetInt64());
    }

    [Fact]
    public void Replace_KeepsIdenticalItems_AndWindowModeSendsMinMax()
    {
        var hub = Hub();
        var (o, uo) = Open(hub, TenantA, Operator);
        var first = Accept(hub, o, uo, Item("k", window: true));
        var device = Guid.NewGuid();
        hub.Telemetry.Offer(Rows(TenantA, Row(device, "temperature", 3, T0), Row(device, "temperature", 1, T0.AddMilliseconds(10)), Row(device, "temperature", 2, T0.AddMilliseconds(20))));
        Pump(hub, T0);
        var values = Assert.Single(Events(o)).Data.GetProperty("values");
        Assert.Equal([1.0, 3.0, 2.0], new[] { "Value.min", "Value.max", "Value" }.Select(n => values.GetProperty(n)[0].GetDouble()));
        Accept(hub, o, uo, Item("k", window: true), Item("k2"));
        Assert.Same(first, o.Telemetry.Single(i => i.Key == "k"));
        Accept(hub, o, uo, Item("k", window: false));
        Assert.NotSame(first, Assert.Single(o.Telemetry));
    }

    [Fact]
    public void Codec_RoundTrips_SplitsBySize_AndRefusesOversize()
    {
        var node = Guid.NewGuid();
        var device = Guid.NewGuid();
        var rows = Enumerable.Range(0, 200).Select(i => Row(device, "temperature", i + 0.5, T0.AddSeconds(i))).ToArray();
        var payloads = TelemetryLiveCodec.EncodeRows(node, Rows(TenantA, rows), maxBytes: 7900, maxPayloads: 8)!;
        Assert.True(payloads.Count > 1);
        Assert.All(payloads, p => Assert.True(System.Text.Encoding.UTF8.GetByteCount(p) <= 7900));
        var decoded = payloads.Select(p => Assert.IsType<TelemetryRelayRows>(TelemetryLiveCodec.Decode(p, ApiFixture.Registry))).ToList();
        Assert.Equal(200, decoded.Sum(d => d.Rows.Rows.Count));
        var last = decoded[^1].Rows.Rows[^1];
        Assert.Equal(199.5, last[SensorReading.Descriptor.FindMember("Value")!.Index].AsDouble);
        Assert.Equal(device, last[SensorReading.Descriptor.FindMember("DeviceId")!.Index].AsGuid);
        Assert.Equal(T0.AddSeconds(199), last[SensorReading.Descriptor.TimeIndex].AsDateTime);
        Assert.All(decoded, d => Assert.Equal(TenantA, d.Rows.TenantId));
        Assert.Null(TelemetryLiveCodec.EncodeRows(node, Rows(TenantA, rows), maxBytes: 7900, maxPayloads: 2));

        var gap = Assert.IsType<TelemetryRelayGap>(TelemetryLiveCodec.Decode(TelemetryLiveCodec.EncodeGap(node, TenantA, SensorReading.EntityId, 42), ApiFixture.Registry));
        Assert.Equal((TenantA, 42L), (gap.TenantId, gap.From));
        var keys = Enumerable.Range(0, 300).Select(_ => (Guid.NewGuid(), SensorReading.EntityId)).ToList();
        var interests = TelemetryLiveCodec.EncodeInterest(node, keys);
        Assert.True(interests.Count > 1);
        Assert.Equal(300, interests.Sum(p => Assert.IsType<TelemetryRelayInterest>(TelemetryLiveCodec.Decode(p, ApiFixture.Registry)).Keys.Count));
        Assert.Null(TelemetryLiveCodec.Decode("""{"v":1,"k":"r","n":"x"}""", ApiFixture.Registry));
        Assert.Null(TelemetryLiveCodec.Decode(payloads[0].Replace(SensorReading.EntityId, Device.EntityId), ApiFixture.Registry));
    }

    [Fact]
    public void Relay_CollectsRowsOnlyForRemoteInterest_AndIgnoresItsOwnNotifications()
    {
        var hub = Hub();
        var bus = hub.Telemetry;
        bus.RelayEnabled = true;
        var device = Guid.NewGuid();
        Assert.False(bus.Offer(Rows(TenantA, Row(device, "temperature", 1, T0))));
        bus.Deliver(new TelemetryRelayInterest(bus.Node, [(TenantA, SensorReading.EntityId)])); // own: ignored
        Assert.False(bus.Wants(TenantA, SensorReading.EntityId));
        bus.Deliver(new TelemetryRelayInterest(Guid.NewGuid(), [(TenantA, SensorReading.EntityId)]));
        Assert.True(bus.Wants(TenantA, SensorReading.EntityId));
        Assert.False(bus.Wants(TenantB, SensorReading.EntityId));
        Assert.True(bus.Offer(Rows(TenantA, Row(device, "temperature", 1, T0))));
        bus.Drain(T0);
        var relay = Assert.Single(bus.TakeRelay());
        Assert.Equal((TenantA, 1), (relay.TenantId, relay.Rows.Count));
        Assert.Empty(bus.TakeRelay());

        // Rows relayed by another node reach local subscribers only (never relayed again).
        var (o, uo) = Open(hub, TenantA, Operator);
        Accept(hub, o, uo, Item("k"));
        bus.Deliver(new TelemetryRelayRows(Guid.NewGuid(), Rows(TenantA, Row(device, "temperature", 4, T0))));
        Pump(hub, T0);
        Assert.Equal(4, Assert.Single(Events(o)).Data.GetProperty("values").GetProperty("Value")[0].GetDouble());
        Assert.Empty(bus.TakeRelay());
    }
}
