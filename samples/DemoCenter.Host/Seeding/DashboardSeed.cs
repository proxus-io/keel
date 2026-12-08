using DemoCenter.Module;
using Keel.AspNetCore;
using Keel.Data.Postgres;
using Keel.Data.Postgres.Dashboards;
using Keel.Runtime.Dashboards;

namespace DemoCenter.Host.Seeding;

#region demo:dashboard-seed
/// <summary>
/// Features views.runtime-dashboards and telemetry.live-dashboards: the runtime dashboards of the demo, stored like a save from the
/// builder — parsed, checked and validated with the author's permissions, then written through the author's own session (audited,
/// version 1 in the history). The admin shares "Plant overview" and "Machine detail" with the organization and "Sales KPIs" with the
/// Manager role only; the manager persona owns a personal dashboard nobody else sees. Each dashboard is created only while its fixed id is
/// missing, so a re-run keeps user edits.
/// </summary>
internal static class DashboardSeed
{
    private const short Personal = 1, Roles = 2, Tenant = 3;

    public static async Task<string?> RunAsync(KeelRuntime runtime, CancellationToken cancellationToken = default)
    {
        if (!runtime.DashboardsActive) return null;
        var created = 0;
        var admin = DemoPersonas.Admin;
        if (await CreateAsync(runtime, admin, PlantDashboards.PlantOverviewId, PlantDashboards.PlantOverview(), Tenant, [], cancellationToken)) created++;
        if (await CreateAsync(runtime, admin, PlantDashboards.MachineDetailId, PlantDashboards.MachineDetail(), Tenant, [], cancellationToken)) created++;
        if (await CreateAsync(runtime, admin, SalesDashboards.SalesKpisId, SalesDashboards.SalesKpis(), Roles, [SalesDashboards.SharedWith], cancellationToken))
            created++;
        if (await CreateAsync(runtime, admin, AnalysisDashboards.AnalysisId, AnalysisDashboards.Analysis(), Tenant, [], cancellationToken)) created++;
        if (await CreateAsync(runtime, DemoPersonas.Manager, PlantDashboards.ManagerWatchId, PlantDashboards.ManagerWatch(), Personal, [], cancellationToken))
            created++;
        return created == 0 ? null : $"views.runtime-dashboards: {created} runtime dashboards";
    }

    private static async Task<bool> CreateAsync(KeelRuntime runtime, Persona author, Guid id, string json, short scope, string[] viewRoles,
        CancellationToken cancellationToken)
    {
        await using var session = runtime.OpenSession(new Keel.Security.CurrentUser(author.UserId, author.TenantId, author.Id, author.Roles));
        var admin = session.Permissions.CanEditTenantSettings;
        var reader = new DashboardReader(session.Context, author.Roles, admin);
        if (await runtime.DashboardStore.GetAsync(reader, id, cancellationToken) is not null) return false;
        var doc = Validate(runtime, session, json);
        var write = new DashboardWrite(scope, viewRoles, [], doc.Title.Default, doc.Folder ?? "", doc.Tags ?? [], doc.ContextEntity,
            DashboardJson.ToJson(doc), "Demo seed");
        await PgDashboardStore.CreateAsync(session, write, admin, cancellationToken, id);
        await session.CommitAsync(cancellationToken);
        return true;
    }

    /// <summary>The document as the builder's save checks it: strict parse, structure and limits, then the model as the author.</summary>
    public static DashboardDocument Validate(KeelRuntime runtime, KeelSession session, string json)
    {
        var doc = DashboardJson.Parse(json);
        DashboardRules.Check(doc);
        new DashboardValidator(runtime.Registry, session.Permissions, session.Context).Validate(doc, null);
        return doc;
    }
}
#endregion
