using Keel.Runtime;
using Keel.Runtime.Time;

namespace Keel.AspNetCore.Http;

/// <summary>
/// Time zone, formatting locale and week start of the call (<see cref="TimeResolution"/>), resolved once when the call starts from the
/// user's and organization's settings (cached, <see cref="KeelRuntime.TimeLayerSeconds"/>), the token's zone claim, the
/// <c>X-Keel-Format-Locale</c> header and <c>Accept-Language</c>. The criteria <see cref="Context"/> is anchored in the viewer zone.
/// </summary>
public sealed partial class KeelCall
{
    /// <summary>Header carrying the client's formatting locale (BCP-47) when the user set none.</summary>
    public const string FormatLocaleHeader = "X-Keel-Format-Locale";

    /// <summary>Header carrying the browser's IANA zone (the device zone); an unknown or malformed value is ignored.</summary>
    public const string DeviceZoneHeader = "X-Keel-Time-Zone";

    /// <summary>The resolved time settings (UTC / the UI language until <see cref="ResolveTimeAsync"/> ran).</summary>
    public ResolvedTime Time { get; private set; } = new(TimeZoneInfo.Utc, "install", "en", "language", DayOfWeek.Monday, TimeZoneInfo.Utc);

    /// <summary>IANA id of the viewer zone (meta <c>timeZone</c>).</summary>
    public string TimeZoneId => Time.ZoneId;

    /// <summary>The viewer zone: how instants are shown and where the caller's relative dates are cut.</summary>
    public TimeZoneInfo ViewerZone => Time.ViewerZone;

    /// <summary>The formatting locale (BCP-47; numbers, dates, CSV decimal separator).</summary>
    public string FormatLocale => Time.FormatLocale;

    /// <summary>The caller's first day of the week.</summary>
    public DayOfWeek WeekStart => Time.WeekStart;

    /// <summary>Anchors this request's relative dates in <paramref name="zone"/> (a request's <c>timeZone</c>, e.g. a dashboard in the
    /// organization's zone); null keeps the viewer zone. An unknown zone is 400.</summary>
    internal void UseAnchorZone(string? zone)
    {
        if (zone is null) return;
        var resolved = KeelTimeZones.Find(zone) ?? throw new KeelQueryException("Unknown time zone in 'timeZone'.");
        Context = Context with { Time = Context.Time with { Zone = resolved } };
    }

    internal async ValueTask ResolveTimeAsync()
    {
        var includeUser = ViewAs is null;
        var layers = await Runtime.TimeLayersAsync(Context.TenantId, Context.UserId, includeUser, Aborted);
        var headers = Http.Request.Headers;
        var device = RunAs is null && headers[DeviceZoneHeader].Count == 1 ? KeelTimeZones.Normalize(headers[DeviceZoneHeader].ToString()) : null;
        Time = TimeResolution.Resolve(layers.Tenant, layers.User, Runtime.SettingDefaults, TimeZone,
            headers[FormatLocaleHeader].Count == 1 ? headers[FormatLocaleHeader].ToString() : null,
            headers.AcceptLanguage.Count > 0 ? headers.AcceptLanguage.ToString() : null, Locale, Runtime.Options.DefaultTimeZone, device);
        if (RunAs?.ZoneId is { } runZone && KeelTimeZones.Find(runZone) is { } pinned)
            Time = Time with { ViewerZone = pinned, ZoneSource = "schedule" };
        Context = Context with
        {
            Time = Time.Anchor,
            SortCollation = await Runtime.SortCollationAsync(Time.FormatLocale, Runtime.SortOrderOf(layers.Tenant, layers.User), Aborted),
        };
        // The last device zone serves work on the user's behalf without a browser; stored only when it changed (never for view-as).
        if (includeUser && device is not null && device != layers.DeviceZone)
            await Runtime.RememberDeviceZoneAsync(Context.TenantId, Context.UserId, device, Aborted);
        if (Runtime.UsesBusinessTime) Context = Context with { Business = await Runtime.BusinessTimeAsync(Context.TenantId, Aborted) };
    }

    /// <summary>
    /// Applies a request's <c>zoneMode</c> (after <see cref="UseAnchorZone"/>): <c>business</c> (default) cuts relative dates per row in the
    /// row's business zone; <c>viewer</c> in the viewer zone; <c>tenant</c> in the organization zone; <c>utc</c> in UTC. A pinned
    /// <c>timeZone</c> always anchors (no per-row zones). Unknown values are 400.
    /// </summary>
    internal void UseZoneMode(string? mode, bool pinned)
    {
        if (pinned)
        {
            Context = Context with { ZoneMode = Keel.Runtime.BusinessTime.ZoneMode.Anchor };
            return;
        }
        Context = mode switch
        {
            null or "business" => Context,
            "viewer" => Context with { ZoneMode = Keel.Runtime.BusinessTime.ZoneMode.Anchor },
            "tenant" => Context with { ZoneMode = Keel.Runtime.BusinessTime.ZoneMode.Anchor,
                Time = Context.Time with { Zone = Time.TenantZone, WeekStart = DayOfWeek.Monday } },
            "utc" => Context with { ZoneMode = Keel.Runtime.BusinessTime.ZoneMode.Anchor, Time = Context.Time with { Zone = TimeZoneInfo.Utc } },
            _ => throw new KeelQueryException("Unknown 'zoneMode' (business, viewer, tenant or utc)."),
        };
    }
}
