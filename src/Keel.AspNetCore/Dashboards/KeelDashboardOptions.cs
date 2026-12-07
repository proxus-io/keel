using Keel.AspNetCore.Schedules;
using Microsoft.Extensions.Configuration;

namespace Keel.AspNetCore.Dashboards;

/// <summary>
/// Runtime dashboards (<c>Keel:Dashboards:*</c>; values outside their range fail at startup): <c>Enabled</c> (true; needs PostgreSQL),
/// <c>RequireCapability</c> (false: every user may build personal dashboards unless a role has <c>DenyDashboards()</c>; true: only
/// administrative roles and roles with <c>AllowDashboards()</c>), <c>MaxPerUser</c> (200 personal dashboards, 1..10000) and
/// <c>MaxShared</c> (1000 shared dashboards per tenant, 1..100000).
/// </summary>
public sealed class KeelDashboardOptions
{
    public bool Enabled { get; set; } = true;
    public bool RequireCapability { get; set; }
    public int MaxPerUser { get; set; } = 200;
    public int MaxShared { get; set; } = 1000;

    public KeelDashboardOptions ReadFrom(IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(section);
        if (section["Enabled"] is { Length: > 0 } enabled) Enabled = bool.Parse(enabled);
        if (section["RequireCapability"] is { Length: > 0 } require) RequireCapability = bool.Parse(require);
        if (KeelScheduleOptions.Read(section, "MaxPerUser", 1, 10_000) is { } perUser) MaxPerUser = (int)perUser;
        if (KeelScheduleOptions.Read(section, "MaxShared", 1, 100_000) is { } shared) MaxShared = (int)shared;
        return this;
    }
}
