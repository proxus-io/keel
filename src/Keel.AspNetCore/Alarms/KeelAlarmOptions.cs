using System.Globalization;
using Keel.Metadata;
using Keel.Runtime.Security;
using Microsoft.Extensions.Configuration;

namespace Keel.AspNetCore.Alarms;

/// <summary>
/// The alarm engine and API (<c>Keel:Alarms:*</c>; values outside their range fail at startup):
/// <list type="bullet">
/// <item><c>Enabled</c> (true): the evaluator runs and <c>/api/alarms*</c> is served when the model declares <c>[Alarm]</c> rules.</item>
/// <item><c>IntervalSeconds</c> (30, 1..3600): how often the evaluator runs; <c>EntitySweepSeconds</c> (60, 1..86400): how often criteria
/// rules are re-checked in full (time-based criteria such as <c>today</c>); changes are also evaluated from the outbox at once.</item>
/// <item><c>LagSeconds</c> (30, 0..3600): telemetry newer than now − lag is not evaluated yet (late readings).
/// <c>InitialLookbackHours</c> (1, 0..9600): where a rule's first evaluation starts. <c>MaxWindowHours</c> (6, 1..168) per query and
/// <c>MaxPassSeconds</c> (20, 1..600) per rule and pass bound the catch-up work. <c>QueryTimeoutSeconds</c> (30, 1..300) per ClickHouse query.</item>
/// <item>Limits: <c>MaxRules</c> (500), <c>MaxInstancesPerTenant</c> (10000 open instances; further raises are skipped and logged),
/// <c>MaxScopesPerRule</c> (10000), <c>MaxShelveMinutes</c> (10080 = 7 days).</item>
/// <item><c>Tenants</c>: tenant ids to evaluate in addition to the user directory's (non-suspended) tenants.</item>
/// </list>
/// </summary>
public sealed class KeelAlarmOptions
{
    public bool Enabled { get; set; } = true;
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(30);
    public TimeSpan EntitySweep { get; set; } = TimeSpan.FromSeconds(60);
    public TimeSpan Lag { get; set; } = TimeSpan.FromSeconds(30);
    public TimeSpan InitialLookback { get; set; } = TimeSpan.FromHours(1);
    public TimeSpan MaxWindow { get; set; } = TimeSpan.FromHours(6);
    public TimeSpan MaxPass { get; set; } = TimeSpan.FromSeconds(20);
    public TimeSpan QueryTimeout { get; set; } = TimeSpan.FromSeconds(30);
    public int MaxRules { get; set; } = 500;
    public int MaxInstancesPerTenant { get; set; } = 10_000;
    public int MaxScopesPerRule { get; set; } = 10_000;
    public int MaxShelveMinutes { get; set; } = 10_080;
    public List<Guid> Tenants { get; } = [];

    public KeelAlarmOptions ReadFrom(IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(section);
        if (section["Enabled"] is { Length: > 0 } enabled) Enabled = bool.Parse(enabled);
        Seconds(section, "IntervalSeconds", 1, 3600, v => Interval = v);
        Seconds(section, "EntitySweepSeconds", 1, 86_400, v => EntitySweep = v);
        Seconds(section, "LagSeconds", 0, 3600, v => Lag = v);
        Seconds(section, "MaxPassSeconds", 1, 600, v => MaxPass = v);
        Seconds(section, "QueryTimeoutSeconds", 1, 300, v => QueryTimeout = v);
        if (section["InitialLookbackHours"] is { Length: > 0 } lookback) InitialLookback = TimeSpan.FromHours(Int(lookback, "InitialLookbackHours", 0, 9600));
        if (section["MaxWindowHours"] is { Length: > 0 } window) MaxWindow = TimeSpan.FromHours(Int(window, "MaxWindowHours", 1, 168));
        if (section["MaxRules"] is { Length: > 0 } rules) MaxRules = Int(rules, "MaxRules", 1, 100_000);
        if (section["MaxInstancesPerTenant"] is { Length: > 0 } instances) MaxInstancesPerTenant = Int(instances, "MaxInstancesPerTenant", 1, 1_000_000);
        if (section["MaxScopesPerRule"] is { Length: > 0 } scopes) MaxScopesPerRule = Int(scopes, "MaxScopesPerRule", 1, 100_000);
        if (section["MaxShelveMinutes"] is { Length: > 0 } shelve) MaxShelveMinutes = Int(shelve, "MaxShelveMinutes", 1, 525_600);
        foreach (var child in section.GetSection("Tenants").GetChildren())
        {
            if (!Guid.TryParse(child.Value, CultureInfo.InvariantCulture, out var tenant) || tenant == Guid.Empty)
                throw new InvalidOperationException($"Keel:Alarms:Tenants: '{child.Value}' is not a tenant id.");
            if (!Tenants.Contains(tenant)) Tenants.Add(tenant);
        }
        return this;
    }

    private static void Seconds(IConfiguration section, string key, int min, int max, Action<TimeSpan> set)
    {
        if (section[key] is { Length: > 0 } text) set(TimeSpan.FromSeconds(Int(text, key, min, max)));
    }

    private static int Int(string text, string key, int min, int max) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) && v >= min && v <= max
            ? v : throw new InvalidOperationException($"Keel:Alarms:{key} must be a whole number from {min} to {max} (got '{text}').");

    /// <summary>Fails at startup on more rules than <see cref="MaxRules"/> or a rule role that no module defines.</summary>
    public void Validate(ModelRegistry registry, SecurityEngine security)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(security);
        var rules = registry.Entities.SelectMany(e => e.Alarms).ToList();
        if (rules.Count > MaxRules)
            throw new InvalidOperationException($"Keel: {rules.Count} alarm rules exceed Keel:Alarms:MaxRules ({MaxRules}).");
        foreach (var rule in rules)
            foreach (var role in rule.Roles)
                if (security.FindRole(role) is null)
                    throw new InvalidOperationException($"Keel: alarm rule '{rule.Id}' names the unknown role '{role}'.");
    }
}
