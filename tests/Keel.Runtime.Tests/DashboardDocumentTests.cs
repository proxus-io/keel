using Keel.Metadata;
using Keel.Runtime.Dashboards;
using Keel.Runtime.Query;
using Keel.Runtime.Security;
using Keel.Runtime.Views;
using Keel.Security;
using Keel.Views;
using Sample.Inventory;
using Sample.Security;
using Sample.Telemetry;

namespace Keel.Runtime.Tests;

/// <summary>Runtime dashboard documents: strict JSON (paths in errors), lossless round trip, structural rules, the per-caller validator /
/// trim, the conversion of code dashboards and the dashboard capabilities.</summary>
public sealed class DashboardDocumentTests
{
    private const string Full = """
        {"schema":"keel.dashboard/v1","title":{"en":"Line 3","tr":"Hat 3"},"description":"d","tags":["oee"],"folder":"Plants/Ist",
         "time":{"from":"thisShift","zone":"business","refresh":10,"quickRanges":["now-1h","today"],"editable":false},
         "variables":[{"kind":"object","name":"machine","label":{"en":"Machine"},"entity":"ENTITY","filter":{"field":"Name","op":"contains","value":"M"},"multi":true,"includeAll":true,"default":"all"},
                      {"kind":"choice","name":"mode","options":[{"value":"a","label":"A"},{"value":"b"}],"default":["a"]},
                      {"kind":"text","name":"q","hidden":true,"default":"x"}],
         "elements":{
           "w1":{"type":"stat","title":"Value","queries":[{"ref":"A","source":"entity","entity":"ENTITY","filter":{"and":[{"field":"Name","op":"eq","param":"q"},{"not":{"field":"Id","op":"in","param":"machine"}}]},"timeField":"UpdatedAt","aggregates":[{"field":"Price","fn":"sum"},{"fn":"count"}],"compare":true}],
                 "time":{"from":"today","hideTime":true},"fieldConfig":{"defaults":{"displayName":"V","unit":"currency","decimals":1,"min":0,"max":1.5,"thresholds":[{"value":null,"color":"green"},{"value":80.5,"color":"#ff0000"}],"thresholdsStyle":"area",
                 "mappings":[{"type":"value","value":"1","text":"On","color":"green"},{"type":"range","from":0,"to":10,"text":{"en":"Low"}}],"color":{"mode":"fixed","fixed":"blue.4"},"noValue":"-"},
                 "overrides":[{"match":{"ref":"A","field":"Price"},"set":{"unit":"EUR","axisPlacement":"right","axisSoftMin":0,"axisSoftMax":2.5}}]},
                 "options":{"z":1,"a":[true,null,"s",{"deep":{"x":-1.25e3}}]},"links":[{"title":"Orders","target":"/orders/${__id}","keepTime":true}],"crossFilter":false},
           "w2":{"type":"acme.gauge3d","queries":[{"ref":"B","hidden":true,"source":"latest","entity":"DEVICE","ids":{"param":"machine"},"series":["Temperature"],"within":"1h","live":{"mode":"last","maxHz":2}}]},
           "w3":{"type":"alarms","queries":[{"ref":"A","source":"alarms","state":"active","minSeverity":"warning","ids":["0195f0c4-0000-7000-8000-000000000001"],"take":20}]},
           "w4":{"type":"markdown","options":{"content":"**hi**"}}},
         "layout":{"kind":"grid","sections":[{"id":"top","title":"Top","collapsed":false,"items":[{"element":"w1","x":0,"y":0,"w":12,"h":4},{"element":"w2","x":12,"y":0,"w":12,"h":4}]},
                                             {"id":"more","items":[{"element":"w3","x":0,"y":0,"w":24,"h":8}]}]},
         "context":{"entity":"ENTITY"},"links":[{"title":"Docs","target":"https://example.com/x","keepVariables":true}],"kiosk":{"density":"tv","theme":"dark"}}
        """;

    private static string Sample => Full.Replace("ENTITY", Product.EntityId, StringComparison.Ordinal).Replace("DEVICE", Device.EntityId, StringComparison.Ordinal);

    private static readonly CriteriaContext Context = CriteriaContext.For(new CurrentUser(Guid.Empty, Guid.Empty, "t", []), DateTimeOffset.UnixEpoch);

    private static EffectivePermissions As(params RoleDefinition[] roles) => new SecurityEngine(Registry, roles).For([.. roles.Select(r => r.Name)]);

    private static EffectivePermissions Role(string name) => new SecurityEngine(Registry, SampleRoles.Roles()).For([name]);

    [Fact]
    public void RoundTrip_IsLossless_AndCanonical()
    {
        var doc = DashboardJson.Parse(Sample);
        var json = DashboardJson.ToJson(doc);
        Assert.Equal(json, DashboardJson.ToJson(DashboardJson.Parse(json)));
        Assert.Equal(Compact(Sample), json);
        Assert.Equal("Hat 3", doc.Title.Resolve("tr-TR"));
        Assert.Equal("Line 3", doc.Title.Resolve("de"));
        Assert.Equal("""{"z":1,"a":[true,null,"s",{"deep":{"x":-1.25e3}}]}""", doc.Find("w1")!.Options);
        DashboardRules.Check(doc);
    }

    private static string Compact(string json)
    {
        using var d = System.Text.Json.JsonDocument.Parse(json);
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var w = new System.Text.Json.Utf8JsonWriter(buffer, new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            d.RootElement.WriteTo(w);
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    [Theory]
    [InlineData("\"kiosk\":{\"density\":\"tv\"", "\"kiosk\":{\"density\":\"tv\",\"extra\":1", "$.kiosk")]
    [InlineData("\"ref\":\"B\",", "\"ref\":\"B\",\"bogus\":true,", "$.elements.w2.queries[0]")]
    [InlineData("\"thresholdsStyle\":\"area\"", "\"thresholdsStyle\":\"dots\"", "$.elements.w1.fieldConfig.defaults.thresholdsStyle")]
    [InlineData("\"axisPlacement\":\"right\"", "\"axisPlacement\":\"top\"", "$.elements.w1.fieldConfig.overrides[0].set.axisPlacement")]
    [InlineData("\"kind\":\"choice\"", "\"kind\":\"radio\"", "$.variables[1].kind")]
    [InlineData("\"w\":12,\"h\":4}", "\"w\":\"12\",\"h\":4}", "$.layout.sections[0].items[0].w")]
    [InlineData("\"schema\":\"keel.dashboard/v1\"", "\"schema\":\"keel.dashboard/v2\"", "$.schema")]
    [InlineData("\"tags\":[\"oee\"]", "\"tags\":[\"oee\"],\"tags\":[]", "$")]
    public void Parse_IsStrict_NamingThePath(string find, string replace, string path)
    {
        var ex = Assert.Throws<CriteriaFormatException>(() => DashboardJson.Parse(Sample.Replace(find, replace, StringComparison.Ordinal)));
        Assert.Equal(path, ex.Path);
    }

    [Theory]
    [InlineData("\"x\":12,\"y\":0,\"w\":12", "\"x\":13,\"y\":0,\"w\":12", "$.layout.sections[0].items[1]")]
    [InlineData("{\"element\":\"w3\",", "{\"element\":\"w1\",", "$.layout.sections[1].items[0].element")]
    [InlineData("\"param\":\"q\"", "\"param\":\"nope\"", "$.elements.w1.queries[0].filter")]
    [InlineData("\"ids\":{\"param\":\"machine\"}", "\"ids\":{\"param\":\"nope\"}", "$.elements.w2.queries[0].ids.param")]
    [InlineData("\"refresh\":10", "\"refresh\":3", "$.time.refresh")]
    [InlineData("\"from\":\"thisShift\"", "\"from\":\"yesterday-ish\"", "$.time.from")]
    [InlineData("\"color\":\"#ff0000\"", "\"color\":\"url(x)\"", "$.elements.w1.fieldConfig.defaults.thresholds[1].color")]
    [InlineData("\"target\":\"/orders/${__id}\"", "\"target\":\"javascript:alert(1)\"", "$.elements.w1.links[0].target")]
    [InlineData("\"target\":\"/orders/${__id}\"", "\"target\":\"//evil.example\"", "$.elements.w1.links[0].target")]
    [InlineData("\"type\":\"acme.gauge3d\"", "\"type\":\"Acme Gauge\"", "$.elements.w2.type")]
    [InlineData("\"default\":[\"a\"]", "\"default\":[\"c\"]", "$.variables[1].default")]
    public void Rules_ReportEveryProblemByPath(string find, string replace, string path)
    {
        var doc = DashboardJson.Parse(Sample.Replace(find, replace, StringComparison.Ordinal));
        var ex = Assert.Throws<KeelValidationException>(() => DashboardRules.Check(doc));
        Assert.True(ex.Errors.ContainsKey(path), string.Join(" | ", ex.Errors.Select(e => e.Key + ": " + string.Join(", ", e.Value))));
    }

    [Fact]
    public void Rules_LimitElementsAndOptionSize()
    {
        var elements = string.Join(",", Enumerable.Range(0, 201).Select(i => $"\"e{i}\":{{\"type\":\"markdown\"}}"));
        var many = "{\"schema\":\"keel.dashboard/v1\",\"title\":\"T\",\"time\":{\"from\":\"now-1h\"},\"elements\":{" + elements + "},\"layout\":{\"kind\":\"grid\",\"sections\":[]}}";
        Assert.Equal("$.elements", Assert.Throws<CriteriaFormatException>(() => DashboardJson.Parse(many)).Path);
        var big = Sample.Replace("\"content\":\"**hi**\"", "\"content\":\"" + new string('x', 4000) + "\",\"more\":[" + string.Join(",", Enumerable.Repeat("\"" + new string('y', 3000) + "\"", 5)) + "]", StringComparison.Ordinal);
        Assert.Equal("$.elements.w4.options", Assert.Throws<CriteriaFormatException>(() => DashboardJson.Parse(big)).Path);
    }

    [Fact]
    public void Validator_UsesTheCallersPermissions_AndTrimsWhatTheViewerCannotRead()
    {
        var doc = DashboardJson.Parse(Sample.Replace("\"field\":\"Price\",\"fn\":\"sum\"", "\"field\":\"Cost\",\"fn\":\"sum\"", StringComparison.Ordinal));
        var manager = new DashboardValidator(Registry, Role(SampleRoles.Manager), Context);
        manager.Validate(doc);
        Assert.Empty(manager.Hidden(doc));

        // Sales may not read Cost: an author error with the path, a hidden widget for a viewer.
        var sales = new DashboardValidator(Registry, Role(SampleRoles.Sales), Context);
        var ex = Assert.Throws<KeelValidationException>(() => sales.Validate(doc));
        Assert.Contains("$.elements.w1.queries[0].aggregates[0].field", ex.Errors.Keys);
        Assert.Equal(["w1", "w2"], sales.Hidden(doc).Order());
        sales.Validate(doc, skip: new HashSet<string> { "w1", "w2" });

        // A variable over an entity the viewer cannot read hides the widgets using it (also through a criteria variable node).
        var onSensors = DashboardJson.Parse(Sample.Replace("\"name\":\"machine\",\"label\":{\"en\":\"Machine\"},\"entity\":\"" + Product.EntityId + "\",\"filter\":{\"field\":\"Name\",\"op\":\"contains\",\"value\":\"M\"}",
            "\"name\":\"machine\",\"entity\":\"" + Category.EntityId + "\"", StringComparison.Ordinal));
        var noCategory = As(RoleDefinition.Create("P", PermissionPolicy.DenyAllByDefault).Allow(Product.EntityId, Keel.Security.Operations.Read).Build());
        Assert.Equal(["w1", "w2"], new DashboardValidator(Registry, noCategory, Context).Hidden(onSensors).Order());

        // Operators of variable nodes are checked against the field type.
        var badOp = DashboardJson.Parse(Sample.Replace("{\"field\":\"Name\",\"op\":\"eq\",\"param\":\"q\"}", "{\"field\":\"Price\",\"op\":\"contains\",\"param\":\"q\"}", StringComparison.Ordinal));
        Assert.Contains("$.elements.w1.queries[0].filter", Assert.Throws<KeelValidationException>(() => manager.Validate(badOp)).Errors.Keys);
    }

    [Fact]
    public void FromCode_ConvertsEveryWidgetKind_OnTheDoubledGrid()
    {
        var registry = new ModelRegistry([.. Registry.Modules, new ProbeModule()]);
        var definition = Assert.Single(ViewRegistry.Build(registry).Dashboards);
        var doc = DashboardFromCode.Convert(registry, definition, definition.Widgets, "Operations", w => w.Caption ?? w.Id, w => w.Markdown ?? "");
        DashboardRules.Check(doc);
        new DashboardValidator(registry, Role(SampleRoles.Manager), Context).Validate(doc);
        Assert.Equal(["stat", "stat", "stat", "stat", "stat", "pie", "list", "timeseries", "markdown"], doc.Elements.Select(e => e.Value.Type));
        var value = (EntityQuery)doc.Find("Value")!.Queries![0];
        Assert.Equal((true, Product.Fields.ReleasedOn, "sum"), (value.Compare, value.TimeField, value.Aggregates![0].Fn));
        Assert.Equal("now-30d", doc.Find("Value")!.Time!.From);
        Assert.Equal(("thisMonth", "Europe/Istanbul"), (doc.Find("Month")!.Time!.From, doc.Find("Month")!.Time!.Zone));
        var trend = (TelemetryQuery)doc.Find("Sensors")!.Queries![0];
        Assert.Equal(SensorReading.EntityId, trend.Entity);
        Assert.NotEmpty(trend.Series);
        Assert.Equal("now-7d", doc.Find("Sensors")!.Time!.From);
        Assert.Equal("""{"content":"Read **me**."}""", doc.Find("Help")!.Options);
        var items = doc.Sections[0].Items;
        // KPIs span 3 of 12 → 6 of 24: four per row; the fifth wraps below.
        Assert.Equal([(0, 0, 6), (6, 0, 6), (12, 0, 6), (18, 0, 6), (0, 4, 6)], items.Take(5).Select(i => (i.X, i.Y, i.W)));
        Assert.Equal(24, items.Single(i => i.Element == "Sensors").W);
    }

    private sealed class ProbeModule : Keel.Modules.KeelModuleManifest
    {
        public override string Name => "Probe";
        public override IReadOnlyList<EntityDescriptor> Entities => [];
        public override IReadOnlyList<Dashboard> Dashboards => [new ProbeOpsDashboard()];
    }

    [Fact]
    public void Capabilities_DenyWins_ShareNeedsSettingsOrAllow()
    {
        var plain = As(RoleDefinition.Create("U", PermissionPolicy.ReadOnlyAllByDefault).Build());
        Assert.True(plain.CanBuildDashboards(requireAllow: false));
        Assert.False(plain.CanBuildDashboards(requireAllow: true));
        Assert.False(plain.CanShareDashboards);
        var sharer = As(RoleDefinition.Create("S", PermissionPolicy.ReadOnlyAllByDefault).AllowDashboards().AllowShareDashboards().Build());
        Assert.True(sharer.CanBuildDashboards(requireAllow: true));
        Assert.True(sharer.CanShareDashboards);
        var admin = As(RoleDefinition.Create("A").Administrative().Build(), RoleDefinition.Create("D", PermissionPolicy.ReadOnlyAllByDefault).DenyDashboards().Build());
        Assert.False(admin.CanBuildDashboards(requireAllow: false));
        Assert.False(admin.CanShareDashboards);
    }
}
