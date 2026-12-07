using System.Collections.Concurrent;
using Keel.Data.Postgres.Settings;
using Keel.Runtime.Query;
using Keel.Runtime.Settings;
using Keel.Runtime.Time;

namespace Keel.AspNetCore;

/// <summary>
/// The settings layers time resolution needs (<c>time.zone</c>, <c>ui.formatLocale</c>, <c>ui.weekStart</c>), cached per (tenant, user)
/// for <see cref="TimeLayerSeconds"/> so a request costs no extra round trip; settings writes in this process drop the affected entries
/// at once (other nodes see a change within the cache period).
/// </summary>
public sealed partial class KeelRuntime
{
    /// <summary>Lifetime of a cached settings layer pair.</summary>
    public const int TimeLayerSeconds = 30;
    private const int MaxTimeLayers = 10_000;
    private readonly ConcurrentDictionary<(Guid Tenant, Guid User), TimeLayers> _timeLayers = new();

    private sealed record TimeLayers(SettingsLayer Tenant, SettingsLayer? User, long Expires);

    /// <summary>True when time settings are read from the database (settings enabled and PostgreSQL configured).</summary>
    private bool TimeSettingsActive => Options.Settings.Enabled && Options.PostgresConnectionString is not null;

    /// <summary>The caller's tenant and (unless <paramref name="includeUser"/> is false, e.g. view-as) user layers; empty when settings are off.</summary>
    internal async ValueTask<(SettingsLayer Tenant, SettingsLayer? User)> TimeLayersAsync(Guid tenant, Guid user, bool includeUser,
        CancellationToken ct)
    {
        if (!TimeSettingsActive) return (SettingsLayer.Empty, null);
        var key = (tenant, includeUser ? user : Guid.Empty);
        var now = Time.GetTimestamp();
        if (_timeLayers.TryGetValue(key, out var cached) && cached.Expires > now) return (cached.Tenant, cached.User);
        var (schema, _) = Options.Settings.Build(Catalog.Locales);
        var context = new CriteriaContext(includeUser ? user : Guid.Empty, tenant, Time.GetUtcNow());
        var (t, u) = await new PgSettingsStore(Postgres.DataSource).GetAsync(context, schema, includeUser, ct);
        if (_timeLayers.Count > MaxTimeLayers) _timeLayers.Clear();
        var entry = new TimeLayers(t.Layer, includeUser ? u.Layer : null, now + TimeLayerSeconds * Time.TimestampFrequency);
        _timeLayers[key] = entry;
        return (entry.Tenant, entry.User);
    }

    /// <summary>Drops cached layers after a settings write: the user's own, or every entry of the tenant (<paramref name="user"/> null).</summary>
    internal void InvalidateTimeLayers(Guid tenant, Guid? user)
    {
        foreach (var key in _timeLayers.Keys)
            if (key.Tenant == tenant && (user is null || key.User == user || key.User == Guid.Empty))
                _timeLayers.TryRemove(key, out _);
    }

    /// <summary>The application defaults of settings (<c>Keel:Settings:Defaults</c>), empty when settings are off.</summary>
    internal IReadOnlyDictionary<string, SettingValue> SettingDefaults =>
        Options.Settings.Enabled ? Options.Settings.Build(Catalog.Locales).App : new Dictionary<string, SettingValue>();

    /// <summary>
    /// The anchor of system sessions of <paramref name="tenant"/>: the organization zone with Monday weeks. Synchronous (it runs where
    /// sessions are created): a cached tenant layer is used; on a miss the install default is returned and the layer is loaded in the
    /// background for the next session.
    /// </summary>
    public TimeAnchor TenantAnchor(Guid tenant)
    {
        if (!TimeSettingsActive) return TimeResolution.TenantAnchor(SettingsLayer.Empty, SettingDefaults, Options.DefaultTimeZone);
        if (_timeLayers.TryGetValue((tenant, Guid.Empty), out var cached) || TryAnyLayer(tenant, out cached))
            return TimeResolution.TenantAnchor(cached!.Tenant, SettingDefaults, Options.DefaultTimeZone);
        _ = Task.Run(async () =>
        {
            try { await TimeLayersAsync(tenant, Guid.Empty, includeUser: false, CancellationToken.None); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { LogTenantZone(Logger, tenant, ex); }
        });
        return TimeResolution.TenantAnchor(SettingsLayer.Empty, SettingDefaults, Options.DefaultTimeZone);
    }

    /// <summary>The organization anchor of <paramref name="tenant"/>, loading its settings when they are not cached.</summary>
    public async Task<TimeAnchor> TenantAnchorAsync(Guid tenant, CancellationToken ct = default)
    {
        var (layer, _) = await TimeLayersAsync(tenant, Guid.Empty, includeUser: false, ct);
        return TimeResolution.TenantAnchor(layer, SettingDefaults, Options.DefaultTimeZone);
    }

    private bool TryAnyLayer(Guid tenant, out TimeLayers? layers)
    {
        foreach (var (key, value) in _timeLayers)
            if (key.Tenant == tenant)
            {
                layers = value;
                return true;
            }
        layers = null;
        return false;
    }

    [Microsoft.Extensions.Logging.LoggerMessage(EventId = 33, Level = Microsoft.Extensions.Logging.LogLevel.Warning,
        Message = "Keel: could not load the time zone settings of tenant {Tenant}; system sessions use the install default zone.")]
    private static partial void LogTenantZone(Microsoft.Extensions.Logging.ILogger logger, Guid tenant, Exception exception);
}
