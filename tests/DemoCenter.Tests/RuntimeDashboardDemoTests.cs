using DemoCenter.Module;
using Keel.Generated;
using Keel.Metadata;
using Keel.Runtime.Dashboards;
using Keel.Runtime.Query;
using Keel.Runtime.Security;

namespace DemoCenter.Tests;

/// <summary>
/// The seeded runtime dashboards (views.runtime-dashboards, telemetry.live-dashboards) pass the builder's save checks with their author's
/// permissions — strict parse, structure, model — and trim per viewer as the feature pages say: the line guest gets the Power gauge as a
/// "no access" stub, the clerk keeps only the content widgets.
/// </summary>
public sealed class RuntimeDashboardDemoTests
{
    private static readonly ModelRegistry Registry = new(KeelModules.All);
    private static readonly SecurityEngine Engine = new(Registry, [.. KeelModules.All.SelectMany(m => m.Roles)]);
    private static readonly CriteriaContext Context = new(DemoPersonas.Admin.UserId, DemoTenants.Acme, DateTimeOffset.UtcNow);

    public static TheoryData<string, string> Documents => new()
    {
        { "plant", DemoRoles.Administrator },
        { "machine", DemoRoles.Administrator },
        { "sales", DemoRoles.Administrator },
        { "watch", DemoRoles.Manager },
    };

    private static string Json(string name) => name switch
    {
        "plant" => PlantDashboards.PlantOverview(),
        "machine" => PlantDashboards.MachineDetail(),
        "sales" => SalesDashboards.SalesKpis(),
        _ => PlantDashboards.ManagerWatch(),
    };

    [Theory]
    [MemberData(nameof(Documents))]
    public void Seeded_documents_validate_as_their_author(string name, string role)
    {
        var doc = DashboardJson.Parse(Json(name));
        DashboardRules.Check(doc);
        new DashboardValidator(Registry, Engine.For([role]), Context).Validate(doc);
        // Round trip: what the store keeps parses again to the same canonical JSON.
        Assert.Equal(DashboardJson.ToJson(doc), DashboardJson.ToJson(DashboardJson.Parse(DashboardJson.ToJson(doc))));
    }

    [Fact]
    public void Plant_overview_trims_per_viewer()
    {
        var doc = DashboardJson.Parse(PlantDashboards.PlantOverview());
        Assert.Empty(new DashboardValidator(Registry, Engine.For([DemoRoles.Manager]), Context).Hidden(doc));
        var lines = new DashboardValidator(Registry, Engine.For([DemoRoles.LineGuest]), Context).Hidden(doc);
        Assert.Equal(["load"], lines.Order(StringComparer.Ordinal));
        var clerk = new DashboardValidator(Registry, Engine.For([DemoRoles.Clerk]), Context).Hidden(doc);
        Assert.DoesNotContain("help", clerk);
        Assert.DoesNotContain("clock", clerk);
        Assert.Contains("trend", clerk);
    }

    [Fact]
    public void Dashboard_capabilities_of_the_demo_roles()
    {
        Assert.True(Engine.For([DemoRoles.Manager]).CanShareDashboards);
        Assert.False(Engine.For([DemoRoles.Viewer]).CanBuildDashboards(requireAllow: false));
        Assert.True(Engine.For([DemoRoles.Clerk]).CanBuildDashboards(requireAllow: false));
        Assert.True(Engine.For([DemoRoles.Manager]).CanBuildDashboards(requireAllow: true));
    }
}
