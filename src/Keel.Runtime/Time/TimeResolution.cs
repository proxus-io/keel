using Keel.Runtime.Settings;

namespace Keel.Runtime.Time;

/// <summary>The zone, formatting locale and week start resolved for one caller (see <see cref="TimeResolution"/>).</summary>
public sealed record ResolvedTime(TimeZoneInfo ViewerZone, string ZoneSource, string FormatLocale, string FormatLocaleSource,
    DayOfWeek WeekStart, TimeZoneInfo TenantZone)
{
    /// <summary>IANA id of <see cref="ViewerZone"/>.</summary>
    public string ZoneId => KeelTimeZones.IdOf(ViewerZone);

    /// <summary>The criteria anchor of the caller's own requests: viewer zone and week start (tenant zone carried for numbering).</summary>
    public TimeAnchor Anchor => new(ViewerZone, WeekStart, TenantZone);
}

/// <summary>
/// Per-request precedence of time zone, formatting locale and first day of the week. A value the organization locked wins over the user's
/// (and over the zone claim and the device). Sources are reported as tokens (<c>user</c>, <c>claim</c>, <c>device</c>, <c>tenant</c>,
/// <c>app</c>, <c>install</c>, <c>header</c>, <c>accept</c>, <c>language</c>).
/// <list type="bullet">
/// <item>Viewer zone = user <c>time.zone</c> ?? token <c>zoneinfo</c> claim ?? the device's zone (<c>X-Keel-Time-Zone</c>, sent by the
/// browser) ?? organization <c>time.zone</c> ?? app default (<c>Keel:Settings:Defaults:time.zone</c>) ?? install default
/// (<c>Keel:Time:DefaultZone</c>) ?? UTC. A locked organization zone wins over all of them.</item>
/// <item>Background zone of a user (work on the user's behalf without a browser: <see cref="UserAnchor"/>) = user <c>time.zone</c> ?? the
/// user's last device zone ?? organization ?? app default ?? install default.</item>
/// <item>Organization zone = organization <c>time.zone</c> ?? app default ?? install default.</item>
/// <item>Formatting locale = user <c>ui.formatLocale</c> ?? organization ?? app default ?? <c>X-Keel-Format-Locale</c> header ?? the first
/// <c>Accept-Language</c> tag ?? the UI language. Client-supplied tags must name a known ISO 639 language and are reduced to language,
/// script and region (<see cref="LocaleTag.FromClient"/>).</item>
/// <item>Week start = user <c>ui.weekStart</c> ?? organization ?? app default ?? <c>auto</c>; <c>auto</c> = CLDR default of the formatting
/// locale (<see cref="WeekStarts.FromLocale"/>).</item>
/// </list>
/// </summary>
public static class TimeResolution
{
    public static ResolvedTime Resolve(SettingsLayer tenant, SettingsLayer? user, IReadOnlyDictionary<string, SettingValue> app,
        string? claimZone, string? headerLocale, string? acceptLanguage, string uiLocale, TimeZoneInfo installZone, string? deviceZone = null)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(installZone);

        var tenantZoneText = Text(tenant, BuiltInSettings.TimeZone) ?? app.GetValueOrDefault(BuiltInSettings.TimeZone)?.Text;
        var tenantZone = tenantZoneText is not null && KeelTimeZones.Find(tenantZoneText) is { } tz ? tz : installZone;

        TimeZoneInfo viewer;
        string zoneSource;
        if (UserText(tenant, user, BuiltInSettings.TimeZone) is { } u && KeelTimeZones.Find(u) is { } uz) (viewer, zoneSource) = (uz, "user");
        else if (!tenant.IsLocked(BuiltInSettings.TimeZone) && KeelTimeZones.Normalize(claimZone) is { } c && KeelTimeZones.Find(c) is { } cz)
            (viewer, zoneSource) = (cz, "claim");
        else if (!tenant.IsLocked(BuiltInSettings.TimeZone) && KeelTimeZones.Normalize(deviceZone) is { } d && KeelTimeZones.Find(d) is { } dz)
            (viewer, zoneSource) = (dz, "device");
        else if (Text(tenant, BuiltInSettings.TimeZone) is { } t && KeelTimeZones.Find(t) is { } tzv) (viewer, zoneSource) = (tzv, "tenant");
        else if (app.GetValueOrDefault(BuiltInSettings.TimeZone)?.Text is { } a && KeelTimeZones.Find(a) is { } az) (viewer, zoneSource) = (az, "app");
        else (viewer, zoneSource) = (installZone, "install");

        string locale, localeSource;
        if (UserText(tenant, user, BuiltInSettings.FormatLocale) is { } ul) (locale, localeSource) = (ul, "user");
        else if (Text(tenant, BuiltInSettings.FormatLocale) is { } tl) (locale, localeSource) = (tl, "tenant");
        else if (app.GetValueOrDefault(BuiltInSettings.FormatLocale)?.Text is { } al) (locale, localeSource) = (al, "app");
        else if (LocaleTag.FromClient(headerLocale) is { } hl) (locale, localeSource) = (hl, "header");
        else if (FirstAcceptLanguage(acceptLanguage) is { } acc) (locale, localeSource) = (acc, "accept");
        else (locale, localeSource) = (LocaleTag.Normalize(uiLocale) ?? "en", "language");

        var week = UserText(tenant, user, BuiltInSettings.WeekStart) ?? Text(tenant, BuiltInSettings.WeekStart)
            ?? app.GetValueOrDefault(BuiltInSettings.WeekStart)?.Text;
        return new ResolvedTime(viewer, zoneSource, locale, localeSource, WeekStarts.Resolve(week, locale), tenantZone);
    }

    /// <summary>
    /// The anchor of work done for a user without a browser (scheduled reports, notifications, jobs on the user's behalf): the user's
    /// <c>time.zone</c> ?? <paramref name="lastDeviceZone"/> (the zone of the user's last browser, stored by the server) ?? organization
    /// ?? app default ?? <paramref name="installZone"/>; a locked organization zone wins. Week start as for requests, from the user's or
    /// organization's settings and formatting locale (else Monday).
    /// </summary>
    public static TimeAnchor UserAnchor(SettingsLayer tenant, SettingsLayer? user, IReadOnlyDictionary<string, SettingValue> app,
        string? lastDeviceZone, TimeZoneInfo installZone)
    {
        var r = Resolve(tenant, user, app, claimZone: null, headerLocale: null, acceptLanguage: null, uiLocale: "en", installZone,
            deviceZone: lastDeviceZone);
        var weekSet = UserText(tenant, user, BuiltInSettings.WeekStart) ?? Text(tenant, BuiltInSettings.WeekStart)
            ?? app.GetValueOrDefault(BuiltInSettings.WeekStart)?.Text;
        // Without a formatting locale or week start setting there is no browser to ask: ISO weeks.
        var week = r.FormatLocaleSource == "language" && weekSet is null or WeekStarts.Auto ? DayOfWeek.Monday : r.WeekStart;
        return new TimeAnchor(r.ViewerZone, week, r.TenantZone);
    }

    /// <summary>The organization anchor (system sessions, jobs): organization zone, Monday weeks (ISO).</summary>
    public static TimeAnchor TenantAnchor(SettingsLayer tenant, IReadOnlyDictionary<string, SettingValue> app, TimeZoneInfo installZone)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        ArgumentNullException.ThrowIfNull(app);
        var text = Text(tenant, BuiltInSettings.TimeZone) ?? app.GetValueOrDefault(BuiltInSettings.TimeZone)?.Text;
        var zone = text is not null && KeelTimeZones.Find(text) is { } z ? z : installZone;
        return new TimeAnchor(zone, DayOfWeek.Monday, zone);
    }

    /// <summary>The highest-priority tag of an <c>Accept-Language</c> value (at most 10 entries; <c>*</c> and q=0 ignored), normalized.</summary>
    public static string? FirstAcceptLanguage(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 1024) return null;
        string? best = null;
        var bestQ = 0.0;
        var count = 0;
        foreach (var part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (++count > 10) break;
            var semi = part.IndexOf(';');
            var tag = (semi < 0 ? part : part[..semi]).Trim();
            var q = 1.0;
            if (semi >= 0)
            {
                var param = part[(semi + 1)..].Trim();
                if (!param.StartsWith("q=", StringComparison.OrdinalIgnoreCase)
                    || !double.TryParse(param[2..], System.Globalization.NumberStyles.AllowDecimalPoint,
                        System.Globalization.CultureInfo.InvariantCulture, out q)) continue;
            }
            if (tag == "*" || q <= bestQ || LocaleTag.FromClient(tag) is not { } normalized) continue;
            (best, bestQ) = (normalized, q);
        }
        return best;
    }

    private static string? Text(SettingsLayer layer, string key) => layer.Values.GetValueOrDefault(key)?.Text;

    private static string? UserText(SettingsLayer tenant, SettingsLayer? user, string key) =>
        user is null || tenant.IsLocked(key) ? null : user.Values.GetValueOrDefault(key)?.Text;
}
