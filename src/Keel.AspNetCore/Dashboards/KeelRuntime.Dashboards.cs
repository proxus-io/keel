using Keel.Data.Postgres.Dashboards;

namespace Keel.AspNetCore;

/// <summary>Runtime dashboards on the runtime: store and activation.</summary>
public sealed partial class KeelRuntime
{
    private PgDashboardStore? _dashboardStore;

    /// <summary>Is the runtime dashboard API on (<c>Keel:Dashboards:Enabled</c> and PostgreSQL)?</summary>
    public bool DashboardsActive => Options.Dashboards.Enabled && Options.PostgresConnectionString is not null;

    public PgDashboardStore DashboardStore => _dashboardStore ??= new PgDashboardStore(Postgres.DataSource);
}
