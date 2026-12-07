using System.Collections.Concurrent;
using Keel.Data.Postgres;
using Keel.Data.Postgres.Settings;
using Keel.Runtime.Query;
using Keel.Runtime.Settings;
using Keel.Runtime.Time;

namespace Keel.AspNetCore;

/// <summary>
/// The settings layers time resolution needs (<c>time.zone</c>, <c>ui.formatLocale</c>, <c>ui.weekStart</c>) and the user's last device
/// zone, cached per (tenant, user) for <see cref="TimeLayerSeconds"/> so a request costs no extra round trip; settings writes in this
/// process drop the affected entries at once (other nodes see a change within the cache period).
/// </summary>
public sealed partial class KeelRuntime
{
    /// <summary>Lifetime of a cached settings layer pair.</summary>
    public const int TimeLayerSeconds = 30;
    private const int MaxTimeLayers = 10_000;
    private readonly ConcurrentDictionary<(Guid Tenant, Guid User), TimeLayers> _timeLayers = new();
    /// <summary>Shortest interval between two stored device zones of one user (a browser alternating zones costs one write per period).</summary>
    public const int DeviceZoneWriteSeconds = 300;
    private readonly ConcurrentDictionary<(Guid Tenant, Guid User), long> _deviceZoneWrites = new();

    /// <summary>A cached entry: organization and user layers and the user's last stored device zone.</summary>
    internal sealed record TimeLayers(SettingsLayer Tenant, SettingsLayer? User, string? DeviceZone, long Expires);

    /// <summary>True when time settings are read from the database (settings enabled and PostgreSQL configured).</summary>
    private bool TimeSettingsActive => Options.Settings.Enabled && Options.PostgresConnectionString is not null;

    /// <summary>The caller's tenant and (unless <paramref name="includeUser"/> is false, e.g. view-as) user layers and last device zone;
    /// empty when settings are off.</summary>
    internal async ValueTask<TimeLayers> TimeLayersAsync(Guid tenant, Guid user, bool includeUser, CancellationToken ct)
    {
        if (!TimeSettingsActive) return new TimeLayers(SettingsLayer.Empty, null, null, 0);
        var key = (tenant, includeUser ? user : Guid.Empty);
        var now = Time.GetTimestamp();
        if (_timeLayers.TryGetValue(key, out var cached) && cached.Expires > now) return cached;
        var (schema, _) = Options.Settings.Build(Catalog.Locales);
        var context = new CriteriaContext(includeUser ? user : Guid.Empty, tenant, Time.GetUtcNow());
        var settings = new PgSettingsStore(Postgres.DataSource).GetAsync(context, schema, includeUser, ct);
        var device = includeUser && user != Guid.Empty ? new PgDeviceZoneStore(Postgres.DataSource).GetAsync(context, ct) : Task.FromResult<string?>(null);
        var (t, u) = await settings;
        if (_timeLayers.Count > MaxTimeLayers) _timeLayers.Clear();
        var entry = new TimeLayers(t.Layer, includeUser ? u.Layer : null, await device, now + TimeLayerSeconds * Time.TimestampFrequency);
        _timeLayers[key] = entry;
        return entry;
    }

    /// <summary>Drops cached layers after a settings write: the user's own, or every entry of the tenant (<paramref name="user"/> null).</summary>
    internal void InvalidateTimeLayers(Guid tenant, Guid? user)
    {
        foreach (var key in _timeLayers.Keys)
            if (key.Tenant == tenant && (user is null || key.User == user || key.User == Guid.Empty))
                _timeLayers.TryRemove(key, out _);
    }

    /// <summary>
    /// Stores the zone of the user's current browser when it differs from the stored one: at most one write per user and node every
    /// <see cref="DeviceZoneWriteSeconds"/> (a later request stores a newer zone once the period is over). A failure is logged, never
    /// surfaced to the request. Returns true when a write was attempted.
    /// </summary>
    internal async ValueTask<bool> RememberDeviceZoneAsync(Guid tenant, Guid user, string zone, CancellationToken ct)
    {
        if (!TimeSettingsActive || user == Guid.Empty) return false;
        var key = (tenant, user);
        if (_timeLayers.TryGetValue(key, out var cached) && cached.DeviceZone == zone) return false;
        if (!TryClaimDeviceZoneWrite(key, Time.GetTimestamp())) return false;
        if (cached is not null) _timeLayers[key] = cached with { DeviceZone = zone };
        try { await new PgDeviceZoneStore(Postgres.DataSource).SaveAsync(new CriteriaContext(user, tenant, Time.GetUtcNow()), zone, ct); }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException) { LogDeviceZone(Logger, tenant, ex); }
        return true;
    }

    /// <summary>True when no device zone of <paramref name="key"/> was stored in the last <see cref="DeviceZoneWriteSeconds"/> (and claims
    /// the slot). Bounded: entries older than the period are pruned when the table grows.</summary>
    internal bool TryClaimDeviceZoneWrite((Guid Tenant, Guid User) key, long now)
    {
        var period = DeviceZoneWriteSeconds * Time.TimestampFrequency;
        if (_deviceZoneWrites.TryGetValue(key, out var last) && now - last < period) return false;
        if (_deviceZoneWrites.Count > MaxTimeLayers)
            foreach (var (k, at) in _deviceZoneWrites)
                if (now - at >= period) _deviceZoneWrites.TryRemove(k, out _);
        if (last == 0 ? !_deviceZoneWrites.TryAdd(key, now) : !_deviceZoneWrites.TryUpdate(key, now, last)) return false;
        return true;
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
        LoadInBackground(tenant, Guid.Empty);
        return TimeResolution.TenantAnchor(SettingsLayer.Empty, SettingDefaults, Options.DefaultTimeZone);
    }

    /// <summary>The organization anchor of <paramref name="tenant"/>, loading its settings when they are not cached.</summary>
    public async Task<TimeAnchor> TenantAnchorAsync(Guid tenant, CancellationToken ct = default)
    {
        var layers = await TimeLayersAsync(tenant, Guid.Empty, includeUser: false, ct);
        return TimeResolution.TenantAnchor(layers.Tenant, SettingDefaults, Options.DefaultTimeZone);
    }

    /// <summary>
    /// The anchor of work done for <paramref name="user"/> without a browser (<see cref="TimeResolution.UserAnchor"/>: the user's
    /// <c>time.zone</c> ?? last device zone ?? organization ?? install default). Synchronous like <see cref="TenantAnchor"/>: on a cache
    /// miss the organization anchor is returned and the user's settings load in the background; prefer <see cref="UserAnchorAsync"/>.
    /// </summary>
    public TimeAnchor UserAnchor(Guid tenant, Guid user)
    {
        if (!TimeSettingsActive || user == Guid.Empty) return TenantAnchor(tenant);
        if (_timeLayers.TryGetValue((tenant, user), out var cached))
            return TimeResolution.UserAnchor(cached.Tenant, cached.User, SettingDefaults, cached.DeviceZone, Options.DefaultTimeZone);
        LoadInBackground(tenant, user);
        return TenantAnchor(tenant);
    }

    /// <summary>The anchor of work done for <paramref name="user"/> without a browser, loading the user's settings when not cached.</summary>
    public async Task<TimeAnchor> UserAnchorAsync(Guid tenant, Guid user, CancellationToken ct = default)
    {
        if (user == Guid.Empty) return await TenantAnchorAsync(tenant, ct);
        var layers = await TimeLayersAsync(tenant, user, includeUser: true, ct);
        return TimeResolution.UserAnchor(layers.Tenant, layers.User, SettingDefaults, layers.DeviceZone, Options.DefaultTimeZone);
    }

    /// <summary>
    /// A session for <paramref name="user"/> outside an HTTP request (reports, notifications, jobs on the user's behalf): like
    /// <see cref="OpenSession"/>, anchored in <see cref="UserAnchorAsync"/>.
    /// </summary>
    public async Task<KeelSession> OpenSessionAsync(Keel.Security.CurrentUser user, IServiceProvider? services = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        var time = await UserAnchorAsync(user.TenantId, user.UserId, ct);
        return KeelSession.Open(Postgres, user, Security.For(user), Time.GetUtcNow(), services, Logger, ct, time);
    }

    private void LoadInBackground(Guid tenant, Guid user) => _ = Task.Run(async () =>
    {
        try { await TimeLayersAsync(tenant, user, includeUser: user != Guid.Empty, CancellationToken.None); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { LogTenantZone(Logger, tenant, ex); }
    });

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
        Message = "Keel: could not load the time zone settings of tenant {Tenant}; sessions use the organization or install default zone.")]
    private static partial void LogTenantZone(Microsoft.Extensions.Logging.ILogger logger, Guid tenant, Exception exception);

    [Microsoft.Extensions.Logging.LoggerMessage(EventId = 34, Level = Microsoft.Extensions.Logging.LogLevel.Warning,
        Message = "Keel: could not store a user's device time zone in tenant {Tenant}.")]
    private static partial void LogDeviceZone(Microsoft.Extensions.Logging.ILogger logger, Guid tenant, Exception exception);
}
