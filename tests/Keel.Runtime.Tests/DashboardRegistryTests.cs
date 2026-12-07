using Keel.Criteria;
using Keel.Metadata;
using Keel.Runtime.Views;
using Keel.Views;
using Sample.Inventory;
using Sample.Security;
using Sample.Telemetry;

namespace Keel.Runtime.Tests;

/// <summary>A valid probe dashboard over the sample model (the test assembly is no module: it is not in any manifest).</summary>
public sealed class ProbeOpsDashboard : Dashboard
{
    public override string Name => "Ops";

    public override void Configure(DashboardBuilder d) => d
        .Caption("Operations").Order(5).RefreshSeconds(30)
        .Kpi("Products", Product.EntityId)
        .Kpi("Value", Product.EntityId, k => k.Sum(Product.Fields.Price).CompareTo(Product.Fields.ReleasedOn, 30)
            .Where(Crit.Eq(Product.Fields.Status, Operand.Of("Active"))))
        .Kpi("Margin", Product.EntityId, k => k.Sum(Product.Fields.Cost))
        .Kpi("Week", Product.EntityId, k => k.CompareTo(Product.Fields.ReleasedOn, ComparePeriod.Week))
        .Kpi("Month", Product.EntityId, k => k.CompareTo(Product.Fields.UpdatedAt, ComparePeriod.Month, "Europe/Istanbul"))
        .Chart("ByStatus", Product.EntityId, c => c.GroupBy(Product.Fields.Status).Kind(DashboardChartKind.Pie))
        .List("Latest", Product.EntityId, l => l.Sort(Product.Fields.UpdatedAt, descending: true).Take(5))
        .Trend("Sensors", SensorReading.EntityId, "Values", range: "7d")
        .Text("Help", "Read **me**.");
}

/// <summary>Every validation rule broken once.</summary>
public sealed class ProbeBrokenDashboard : Dashboard
{
    public override string Name => "Broken";

    public override void Configure(DashboardBuilder d) => d
        .RefreshSeconds(5)
        .Kpi("Unknown", "Nope.Nope")
        .Kpi("Text", Product.EntityId, k => k.Sum(Product.Fields.Name))
        .Kpi("Compare", Product.EntityId, k => k.CompareTo(Product.Fields.Stock, 0))
        .Kpi("Zone", Product.EntityId, k => k.CompareTo(Product.Fields.ReleasedOn, ComparePeriod.Month, "Mars/Olympus"))
        .Chart("Group", Product.EntityId, c => c.GroupBy("Nope").Top(99))
        .List("View", Product.EntityId, l => l.View("Missing").Take(0))
        .Trend("NotTelemetry", Product.EntityId, "Values")
        .Trend("Range", SensorReading.EntityId, "Values", range: "3w")
        .Text("Span", "x", span: 13)
        .Text("Empty", " ");
}

/// <summary>Dashboards: startup validation (developer errors listed together) and the per-caller trim of widgets.</summary>
public sealed class DashboardRegistryTests
{
    private sealed class Module(params Dashboard[] dashboards) : Keel.Modules.KeelModuleManifest
    {
        public override string Name => "Probe";
        public override IReadOnlyList<EntityDescriptor> Entities => [];
        public override IReadOnlyList<Dashboard> Dashboards => dashboards;
    }

    private static readonly ModelRegistry WithOps = new([.. Registry.Modules, new Module(new ProbeOpsDashboard())]);

    private static DashboardDefinition Build() => Assert.Single(ViewRegistry.Build(WithOps).Dashboards);

    [Fact]
    public void ValidDashboard_IsBuilt_WithItsWidgetsInOrder()
    {
        var d = Build();
        Assert.Equal("Probe.Ops", d.Id);
        Assert.Equal("Operations", d.Caption);
        Assert.Equal(30, d.RefreshSeconds);
        Assert.Equal("Dashboards", d.NavigationGroup);
        Assert.Equal(["Products", "Value", "Margin", "Week", "Month", "ByStatus", "Latest", "Sensors", "Help"], d.Widgets.Select(w => w.Id));
        Assert.Equal(3, d.Widgets[0].Span);
        Assert.Equal(12, d.Widgets.Single(w => w.Id == "Sensors").Span);
    }

    [Fact]
    public void InvalidDashboard_FailsStartup_ListingEveryProblem()
    {
        var registry = new ModelRegistry([.. Registry.Modules, new Module(new ProbeBrokenDashboard())]);
        var ex = Assert.Throws<InvalidOperationException>(() => ViewRegistry.Build(registry));
        foreach (var expected in new[]
                 {
                     "RefreshSeconds must be 0 or between 10 and 86400",
                     "widget 'Unknown': 'Nope.Nope' is not an [Entity]",
                     "widget 'Text': 'Name' is not a numeric member",
                     "widget 'Compare': CompareTo days must be between 1 and 3650",
                     "widget 'Compare': 'Stock' is not a date or date-time member",
                     "widget 'Zone': CompareTo time zone 'Mars/Olympus' must be a known IANA zone id",
                     "widget 'Group': Top must be between 1 and 50",
                     "widget 'Group':",
                     "widget 'View': Take must be between 1 and 50",
                     "widget 'View': 'Inventory.Product' has no list view 'Missing'",
                     "widget 'NotTelemetry': 'Inventory.Product' is not a telemetry entity",
                     "widget 'Range': range '3w' is not one of",
                     "widget 'Span': Span must be between 1 and 12",
                     "widget 'Empty': the text must have 1 to 4000 characters",
                 })
            Assert.Contains(expected, ex.Message);
    }

    [Fact]
    public void DuplicateNames_AreRejected()
    {
        var registry = new ModelRegistry([.. Registry.Modules, new Module(new ProbeOpsDashboard(), new ProbeOpsDashboard())]);
        Assert.Contains("'Probe.Ops': declared twice", Assert.Throws<InvalidOperationException>(() => ViewRegistry.Build(registry)).Message);
    }

    [Fact]
    public void Visible_DropsWidgets_TheCallerCannotRead()
    {
        var d = Build();
        List<string> For(string role) => [.. DashboardRegistry.Visible(WithOps, d, As(role), Context).Select(w => w.Id)];

        Assert.Equal(["Products", "Value", "Margin", "Week", "Month", "ByStatus", "Latest", "Sensors", "Help"], For(SampleRoles.Manager));
        // Viewer: Cost is unreadable (the Margin sum would reveal it) and sensor readings are denied.
        Assert.Equal(["Products", "Value", "Week", "Month", "ByStatus", "Latest", "Help"], For(SampleRoles.Viewer));
    }

    [Fact]
    public void Visible_DropsWidgets_OfUnreadableEntities_ButKeepsText()
    {
        var d = Build();
        var none = Engine.For([]);
        Assert.Equal(["Help"], DashboardRegistry.Visible(WithOps, d, none, Context).Select(w => w.Id));
    }

    [Fact]
    public void TranslationKeys_CoverDashboards_AndWidgets()
    {
        var known = Keel.Runtime.I18n.TranslationKeys.Known(WithOps, ViewRegistry.Build(WithOps));
        Assert.Contains("dashboard:Probe.Ops", known);
        Assert.Contains("dashboard:Probe.Ops/Value", known);
        Assert.Contains("dashboard:Probe.Ops/Help.text", known);
        Assert.DoesNotContain("dashboard:Probe.Ops/Value.text", known);
    }
}
