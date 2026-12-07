using System.Diagnostics;
using DemoCenter.Module;
using Keel.AspNetCore;
using Keel.Criteria;
using Keel.Data.Postgres;
using Keel.Generated;

namespace DemoCenter.Host.Seeding;

/// <summary>
/// <c>keel demo seed</c>: runs every <see cref="DemoSeeds.All"/> entry whose <see cref="SeedMarker"/> (feature, version) is missing, each
/// through system sessions of a <see cref="KeelRuntime"/> (logic, validation and audit run as for any write). Re-runnable.
/// </summary>
internal static class DemoSeedRunner
{
    public static async Task<int> RunAsync(KeelOptions options, TextWriter output)
    {
        options.Modules = KeelModules.All;
        await using var runtime = new KeelRuntime(options, TimeProvider.System);
        var watch = Stopwatch.StartNew();
        var context = new DemoSeedContext(
            (tenant, reason) => runtime.CreateSystemSession(tenant, reason),
            (session, entity, id) => ((KeelSession)session).Create(entity, id).Object,
            DateTimeOffset.UtcNow);
        var ran = 0;
        foreach (var seed in DemoSeeds.All)
        {
            await using (var check = runtime.CreateSystemSession(DemoTenants.Acme, "demo seed marker"))
            {
                var marker = await check.FindObjectAsync<SeedMarker>(Crit.Eq(SeedMarker.Fields.Feature, Operand.Of(seed.Feature)));
                if (marker is not null && marker.Version >= seed.Version) continue;
            }
            var step = Stopwatch.StartNew();
            await seed.SeedAsync(context, CancellationToken.None);
            await using (var mark = runtime.CreateSystemSession(DemoTenants.Acme, "demo seed marker"))
            {
                var marker = await mark.FindObjectAsync<SeedMarker>(Crit.Eq(SeedMarker.Fields.Feature, Operand.Of(seed.Feature)))
                    ?? mark.Create<SeedMarker>();
                marker.Feature = seed.Feature;
                marker.Version = seed.Version;
                await mark.CommitAsync();
            }
            ran++;
            await output.WriteLineAsync($"  {seed.Feature} v{seed.Version}: {step.ElapsedMilliseconds} ms");
        }
        if (await SeedBrandingAsync(runtime)) await output.WriteLineAsync("  ui.themes: Globex branding");
        if (await SeedSettingsAsync(runtime)) await output.WriteLineAsync("  ui.show-strategies / ui.time-zones: persona preferences");
        if (await SeedUsersAsync(runtime)) await output.WriteLineAsync("  security.users: user directory");
        if (await ObjectSetSeed.RunAsync(runtime) is { } objectSets) await output.WriteLineAsync("  " + objectSets);
        if (await ScheduleSeed.RunAsync(runtime) is { } schedules) await output.WriteLineAsync("  " + schedules);
        if (await DashboardSeed.RunAsync(runtime) is { } dashboards) await output.WriteLineAsync("  " + dashboards);
        if (await WorkCalendarSeed.RunAsync(runtime) is { } calendars) await output.WriteLineAsync("  " + calendars);
        if (await TelemetrySeed.RunAsync(runtime, DateTimeOffset.UtcNow) is { } telemetry) await output.WriteLineAsync("  " + telemetry);
        if (await SignalSeed.RunAsync(runtime, DateTimeOffset.UtcNow) is { } signals) await output.WriteLineAsync("  " + signals);
        if (runtime.AlarmsActive)
        {
            // Feature telemetry.alarms: a full replay now (30 days of readings, the overdue tickets), so the demo opens with its alarms. A
            // running host's evaluator may already have passed the empty tables during the seed; the replay restarts each rule's memory.
            await runtime.AlarmEngine.ReplayAsync(CancellationToken.None);
            await output.WriteLineAsync("  telemetry.alarms: evaluated");
        }
        await output.WriteLineAsync($"Demo seed complete: {ran} of {DemoSeeds.All.Count} seeds ran in {watch.ElapsedMilliseconds} ms.");
        return 0;
    }

    #region demo:branding-seed
    /// <summary>
    /// Feature ui.themes: Globex gets its own branding (tokens only, audited like any branding change), so the admin persona of Acme can
    /// edit Acme's branding while the globex persona keeps seeing Globex's. Runs only while Globex has no branding.
    /// </summary>
    private static async Task<bool> SeedBrandingAsync(KeelRuntime runtime)
    {
        await using var session = runtime.CreateSystemSession(DemoTenants.Globex, "demo seed: ui.themes branding");
        var store = new Keel.Data.Postgres.Branding.PgBrandingStore(runtime.Postgres.DataSource);
        if ((await store.GetAsync(session.Context)).Version != 0) return false;
        var globex = Keel.Runtime.Branding.BrandingRules.Validate("Globex Control", "#0b7285", "xs", "neo-grotesque", "industrial-dark");
        await Keel.Data.Postgres.Branding.PgBrandingStore.SaveAsync(session, globex, expectedVersion: 0);
        await session.CommitAsync();
        return true;
    }
    #endregion

    #region demo:users-seed
    /// <summary>
    /// Feature security.users: every persona is in the user directory before its first login (names for user references such as
    /// Asset.ResponsibleId), and Ines Inactive is deactivated — her valid token gets 403 on every request. Role assignments start empty
    /// (the demo host runs RoleSource = union: token roles plus assigned ones). Runs only while the directory has no Ines.
    /// </summary>
    private static async Task<bool> SeedUsersAsync(KeelRuntime runtime)
    {
        if (!runtime.UsersActive) return false;
        var store = new Keel.Data.Postgres.Users.PgUserStore(runtime.Postgres.DataSource);
        var inactive = DemoPersonas.Inactive;
        var probe = new Keel.Runtime.Query.CriteriaContext(Guid.Empty, inactive.TenantId, DateTimeOffset.UtcNow);
        if (await store.GetAsync(probe, inactive.UserId) is not null) return false;
        foreach (var tenant in DemoPersonas.All.GroupBy(p => p.TenantId))
        {
            await using var session = runtime.CreateSystemSession(tenant.Key, "demo seed: security.users directory");
            foreach (var p in tenant)
                await Keel.Data.Postgres.Users.PgUserStore.EnsureAsync(session, p.UserId, p.Name, DemoEndpoints.Email(p), [], active: p != inactive);
            await session.CommitAsync();
        }
        return true;
    }
    #endregion

    #region demo:settings-seed
    /// <summary>
    /// Feature ui.show-strategies: the manager persona prefers tabs with details in a drawer, while the other personas keep the app
    /// defaults (one page at a time). Feature ui.time-zones: carla formats like the US (<c>ui.formatLocale</c> en-US, so her weeks start on
    /// Sunday). Stored through each persona's own session like a change on the settings page, only while the persona has no preferences.
    /// </summary>
    private static async Task<bool> SeedSettingsAsync(KeelRuntime runtime)
    {
        if (!runtime.Options.Settings.Enabled) return false;
        var manager = await SavePreferencesAsync(runtime, DemoPersonas.Manager, new(StringComparer.Ordinal)
        {
            ["ui.viewStrategy"] = Keel.Runtime.Settings.SettingValue.Choice("tabs"),
            ["ui.detailOpenMode"] = Keel.Runtime.Settings.SettingValue.Choice("drawer"),
        });
        var carla = await SavePreferencesAsync(runtime, DemoPersonas.Carla, new(StringComparer.Ordinal)
        {
            ["ui.formatLocale"] = Keel.Runtime.Settings.SettingValue.Locale("en-US"),
        });
        return manager || carla;
    }

    private static async Task<bool> SavePreferencesAsync(KeelRuntime runtime, Persona persona,
        Dictionary<string, Keel.Runtime.Settings.SettingValue> preferences)
    {
        var (schema, _) = runtime.Options.Settings.Build(runtime.Catalog.Locales);
        await using var session = runtime.OpenSession(new Keel.Security.CurrentUser(persona.UserId, persona.TenantId, persona.Id, persona.Roles));
        var store = new Keel.Data.Postgres.Settings.PgSettingsStore(runtime.Postgres.DataSource);
        if ((await store.GetAsync(session.Context, schema, includeUser: true)).User.Version != 0) return false;
        await Keel.Data.Postgres.Settings.PgSettingsStore.SaveUserAsync(session, new Keel.Runtime.Settings.SettingsLayer(preferences, []),
            expectedVersion: 0);
        await session.CommitAsync();
        return true;
    }
    #endregion
}
