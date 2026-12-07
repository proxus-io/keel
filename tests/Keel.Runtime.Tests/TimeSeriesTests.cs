using Keel.Runtime.Telemetry;
using Keel.Security;

namespace Keel.Runtime.Tests;

/// <summary>
/// Time-series properties: registry resolution and startup validation, series as members for permissions, <see cref="SeriesAccess"/>,
/// the object query (grouping by source / tag, rollups through a relation) and the latest-value statement.
/// </summary>
public sealed class TimeSeriesTests
{
    private static readonly EntityDescriptor D = Device.Descriptor;

    private static EffectivePermissions With(params RoleDefinition[] roles) => new SecurityEngine(Registry, roles).For([.. roles.Select(r => r.Name)]);

    [Fact]
    public void Registry_ResolvesSources_UnitsAndSemantics()
    {
        var temperature = D.FindSeries("Temperature")!;
        var source = Registry.SourceOf(temperature)!;
        Assert.Equal((SensorReading.EntityId, "Value", "DeviceId", "Metric"), (source.Entity.Id, source.Value.Name, source.Key.Name, source.TagMember!.Name));
        Assert.Equal("temperature", temperature.Tag);
        Assert.Equal("°C", Registry.UnitOf(D, temperature));
        Assert.Equal((SeriesInterpolation.Step, TrendAggregate.Max), (D.FindSeries("Humidity")!.Interpolation, D.FindSeries("Humidity")!.Aggregate));
        Assert.Null(Registry.RollupOf(D, temperature));
    }

    [Fact]
    public void SeriesAreMembers_ForPermissions()
    {
        var operatorPermissions = Engine.For([SampleRoles.TelemetryOperator]);
        Assert.Equal(["Temperature", "Humidity"], SeriesAccess.Readable(Registry, operatorPermissions, D).Select(s => s.Name));

        var denied = With(RoleDefinition.Create("NoHumidity", PermissionPolicy.DenyAllByDefault)
            .Allow(D.Id, Operations.Read).DenyMembers(D.Id, Operations.Read, "Humidity").Allow(SensorReading.EntityId, Operations.Read).Build());
        Assert.Equal(["Temperature"], SeriesAccess.Readable(Registry, denied, D).Select(s => s.Name));

        // A member-only grant lists what is readable: a series not listed is hidden.
        var membersOnly = With(RoleDefinition.Create("NameAndTemperature", PermissionPolicy.DenyAllByDefault)
            .AllowMembers(D.Id, Operations.Read, Device.Fields.Name, "Temperature").Allow(SensorReading.EntityId, Operations.Read).Build());
        Assert.Equal(["Temperature"], SeriesAccess.Readable(Registry, membersOnly, D).Select(s => s.Name));

        // The source side: no telemetry read, or the value member denied ⇒ no series at all.
        Assert.Empty(SeriesAccess.Readable(Registry, Engine.For([SampleRoles.Viewer]), D));
        var noValue = With(RoleDefinition.Create("NoValue", PermissionPolicy.DenyAllByDefault).Allow(D.Id, Operations.Read)
            .Allow(SensorReading.EntityId, Operations.Read).DenyMembers(SensorReading.EntityId, Operations.Read, SensorReading.Fields.Value).Build());
        Assert.Empty(SeriesAccess.Readable(Registry, noValue, D));

        // The same 400 for unknown and denied names; unknown series names in roles are startup errors.
        var a = Assert.Throws<KeelQueryException>(() => SeriesAccess.Require(Registry, denied, D, "Humidity")).Message;
        var b = Assert.Throws<KeelQueryException>(() => SeriesAccess.Require(Registry, denied, D, "Humidiyt")).Message;
        Assert.Equal(b.Replace("Humidiyt", "Humidity", StringComparison.Ordinal), a);
        Assert.Throws<InvalidOperationException>(() => new SecurityEngine(Registry,
            [RoleDefinition.Create("Bad", PermissionPolicy.DenyAllByDefault).DenyMembers(D.Id, Operations.Read, "Pressure").Build()]));
    }

    [Fact]
    public async Task ObjectQuery_GroupsBySourceAndTag_AndBuildsTheObjectFilter()
    {
        var permissions = Engine.For([SampleRoles.TelemetryOperator]);
        var id = Guid.Parse("0d000000-0000-4000-8000-000000000001");
        var requests = new List<SeriesRequest>();
        var from = new DateTimeOffset(2026, 12, 4, 0, 0, 0, TimeSpan.Zero);
        var query = new ObjectSeriesQuery(Registry, permissions, TimeSpan.FromDays(366));
        var request = new SeriesRequest
        {
            From = from, To = from.AddHours(2), Bucket = "1h",
            Series = [new("Temperature", TrendAggregate.Avg), new("Temperature", TrendAggregate.Max), new("Humidity", TrendAggregate.Max)],
        };
        var result = await query.RunAsync(D, id, request, (_, _, _) => throw new InvalidOperationException("no rollups"), (source, inner, ct) =>
        {
            requests.Add(inner);
            var plan = ClickHouse.PlanSeries(source, inner, permissions.For(source));
            var rows = new SeriesResultWriter(plan);
            var values = new TypedValue[2 + inner.Series.Count];
            values[0] = TypedValue.Int64(1);
            values[1] = TypedValue.Int64(3);
            for (var i = 0; i < inner.Series.Count; i++) values[2 + i] = TypedValue.Double(10 * (requests.Count) + i);
            rows.Add(values);
            return Task.FromResult(rows);
        }, TestContext.Current.CancellationToken);

        Assert.Equal(2, requests.Count); // one statement per tag
        Assert.Equal(["Avg(Value)", "Max(Value)"], requests[0].Series.Select(s => s.Label));
        Assert.Equal(Crit.And(Crit.Eq("DeviceId", Operand.Of(id)), Crit.Eq("Metric", Operand.Of("temperature"))).ToString(), requests[0].Filter!.ToString());
        Assert.Equal("1h", requests[1].Bucket);
        Assert.Null(result.Value(0, 0));
        Assert.Equal(10, result.Value(0, 1)!.Value.AsDouble);
        Assert.Equal(11, result.Value(1, 1)!.Value.AsDouble);
        Assert.Equal(20, result.Value(2, 1)!.Value.AsDouble);

        Assert.Throws<KeelQueryException>(() => query.RunAsync(D, id, new SeriesRequest
        {
            From = from, To = from.AddHours(1), SplitBy = "Metric", Series = [new("Temperature", TrendAggregate.Avg)],
        }, (_, _, _) => throw new InvalidOperationException(), (_, _, _) => throw new InvalidOperationException(), TestContext.Current.CancellationToken).GetAwaiter().GetResult());
    }

    [Fact]
    public void KeyFilter_UsesInForRollups()
    {
        var source = Registry.SourceOf(D.FindSeries("Temperature")!)!;
        var a = Guid.Parse("0d000000-0000-4000-8000-00000000000a");
        var b = Guid.Parse("0d000000-0000-4000-8000-00000000000b");
        Assert.Equal(Crit.And(Crit.In("DeviceId", Operand.Of(a), Operand.Of(b)), Crit.Eq("Metric", Operand.Of("t"))).ToString(),
            ObjectSeriesQuery.KeyFilter(source, [a, b], "t").ToString());
    }

    [Fact]
    public void Latest_IsOneSecuredStatementPerSource()
    {
        var restricted = With(RoleDefinition.Create("Restricted", PermissionPolicy.DenyAllByDefault).Allow(D.Id, Operations.Read)
            .Allow(SensorReading.EntityId, Operations.Read).DenyObjects(SensorReading.EntityId, Crit.Eq("Quality", Operand.Of(13)), Operations.Read).Build());
        var r = SensorReading.Descriptor;
        var id = Guid.Parse("0d000000-0000-4000-8000-000000000001");
        var from = new DateTimeOffset(2026, 12, 4, 0, 0, 0, TimeSpan.Zero);
        var spec = ClickHouse.BuildLatest(r, restricted.For(r), Context, "DeviceId", [id], ["Value"], Crit.Eq("Metric", Operand.Of("temperature")),
            from, from.AddHours(24));
        Assert.StartsWith("SELECT t.`device_id`, max(t.`timestamp`), argMax(t.`value`, t.`timestamp`) FROM `telemetry`.`sensor_reading` AS t WHERE t.`tenant_id` = {p1:UUID}", spec.Sql);
        Assert.Contains("t.`quality` = {", spec.Sql); // the object deny filters rows before argMax
        Assert.Contains("t.`device_id` IN ({", spec.Sql);
        Assert.EndsWith("GROUP BY t.`device_id` LIMIT 1", spec.Sql.TrimEnd());
        Assert.Throws<KeelQueryException>(() => ClickHouse.BuildLatest(r, restricted.For(r), Context, "DeviceId", [id], ["Nope"], null, from, from.AddHours(1)));
    }

    private static EntityDescriptor ProbeEntity(string name, EntityKind kind, IReadOnlyList<MemberDescriptor> members,
        IReadOnlyList<TimeSeriesDescriptor>? series = null, int time = -1) => new()
    {
        Id = "Probe." + name, Name = name, Module = "Probe", Schema = "probe", Table = name.ToLowerInvariant(), Caption = name, Kind = kind,
        KeyIndex = kind == EntityKind.Entity ? 0 : -1, TimeIndex = time, Members = members, Series = series ?? [],
    };

    private static MemberDescriptor M(string entity, string name, int index, DataType type, bool key = false, string? reference = null) =>
        new()
        {
            Id = $"Probe.{entity}.{name}", Name = name, Column = name.ToLowerInvariant(), Index = index, DataType = type, Caption = name, IsKey = key,
            ReferenceEntityId = reference,
        };

    private static TimeSeriesDescriptor Bound(string name, string value = "Value", string key = "MachineId", string source = "Probe.Reading") =>
        new() { Name = name, Caption = name, SourceEntityId = source, ValueMember = value, KeyMember = key };

    /// <summary>Reading (telemetry) → Machine (series T, reference LineId) → Line (rollups over the inverse end "machines").</summary>
    private static ModelRegistry Probe(IReadOnlyList<TimeSeriesDescriptor> machine, IReadOnlyList<TimeSeriesDescriptor>? line = null)
    {
        var reading = ProbeEntity("Reading", EntityKind.Telemetry,
            [M("Reading", "MachineId", 0, DataType.Guid), M("Reading", "Value", 1, DataType.Double), M("Reading", "At", 2, DataType.DateTime)], time: 2);
        return new([new ProbeModule(reading,
            ProbeEntity("Machine", EntityKind.Entity,
                [M("Machine", "Id", 0, DataType.Guid, key: true), M("Machine", "Name", 1, DataType.String), M("Machine", "LineId", 2, DataType.Guid, reference: "Probe.Line")],
                machine),
            ProbeEntity("Line", EntityKind.Entity, [M("Line", "Id", 0, DataType.Guid, key: true)], line))]);
    }

    [Fact]
    public void StartupValidation_RejectsBrokenBindings()
    {
        var ok = Probe([Bound("T")]);
        Assert.Equal("Probe.Reading", ok.SourceOf(ok.Get("Probe.Machine").Series[0])!.Entity.Id);
        Assert.Contains("not a [Telemetry]", Assert.Throws<InvalidOperationException>(() => Probe([Bound("T", source: "Probe.Machine")])).Message);
        Assert.Contains("not a numeric", Assert.Throws<InvalidOperationException>(() => Probe([Bound("T", value: "MachineId")])).Message);
        Assert.Contains("not a Guid", Assert.Throws<InvalidOperationException>(() => Probe([Bound("T", key: "Value")])).Message);
        Assert.Contains("already used", Assert.Throws<InvalidOperationException>(() => Probe([Bound("Name")])).Message);
        TimeSeriesDescriptor Rollup(string relation, string series) =>
            new() { Name = "R", Caption = "R", Rollup = new TimeSeriesRollupDescriptor(relation, series) };
        Assert.Contains("not a relation end", Assert.Throws<InvalidOperationException>(() => Probe([Bound("T")], [Rollup("lines", "T")])).Message);
        Assert.Contains("has no time series", Assert.Throws<InvalidOperationException>(() => Probe([Bound("T")], [Rollup("machines", "X")])).Message);
        var rollups = Probe([Bound("T")], [Rollup("machines", "T")]);
        var r = rollups.RollupOf(rollups.Get("Probe.Line"), rollups.Get("Probe.Line").Series[0])!.Value;
        Assert.Equal(("machines", "Probe.Machine", "T"), (r.End.Name, r.Entity.Id, r.Series.Name));
    }

    [Fact]
    public async Task Rollup_ReadsTheRelatedObjects_ThroughTheRelation()
    {
        var registry = Probe([Bound("T")], [new TimeSeriesDescriptor { Name = "AvgT", Caption = "Avg T", Rollup = new TimeSeriesRollupDescriptor("machines", "T") }]);
        var line = registry.Get("Probe.Line");
        var permissions = new SecurityEngine(registry, [RoleDefinition.Create("All", PermissionPolicy.AllowAllByDefault).Build()]).For(["All"]);
        Assert.Equal(["AvgT"], SeriesAccess.Readable(registry, permissions, line).Select(s => s.Name));
        var children = new[] { Guid.Parse("0d000000-0000-4000-8000-00000000000a"), Guid.Parse("0d000000-0000-4000-8000-00000000000b") };
        var from = new DateTimeOffset(2026, 12, 4, 0, 0, 0, TimeSpan.Zero);
        var request = new SeriesRequest { From = from, To = from.AddHours(1), Bucket = "1h", Series = [new("AvgT", TrendAggregate.Avg)] };
        var query = new ObjectSeriesQuery(registry, permissions, TimeSpan.FromDays(366));
        SeriesRequest? seen = null;
        RelationEnd? asked = null;
        var result = await query.RunAsync(line, Guid.NewGuid(), request, (end, _, _) =>
        {
            asked = end;
            return Task.FromResult<(IReadOnlyList<Guid>, bool)>((children, true));
        }, (source, inner, _) =>
        {
            seen = inner;
            return Task.FromResult(new SeriesResultWriter(ClickHouse.PlanSeries(source, inner, permissions.For(source))));
        }, TestContext.Current.CancellationToken);
        Assert.Equal("machines", asked!.Value.Name);
        Assert.Equal(Crit.In("MachineId", Operand.Of(children[0]), Operand.Of(children[1])).ToString(), seen!.Filter!.ToString());
        Assert.Equal([new ObjectSeriesResult.RollupInfo("machines", 2, true)], result.Rollups);

        // No related objects: no statement, only gaps.
        seen = null;
        var empty = await query.RunAsync(line, Guid.NewGuid(), request, (_, _, _) => Task.FromResult<(IReadOnlyList<Guid>, bool)>(([], false)),
            (_, _, _) => throw new InvalidOperationException("no statement expected"), TestContext.Current.CancellationToken);
        Assert.Null(empty.Value(0, 0));
    }

    private sealed class ProbeModule(params EntityDescriptor[] entities) : Keel.Modules.KeelModuleManifest
    {
        public override string Name => "Probe";
        public override IReadOnlyList<EntityDescriptor> Entities => entities;
    }
}
