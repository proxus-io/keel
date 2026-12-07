namespace Keel.Runtime.Time;

/// <summary>
/// Time zone ids: IANA ids are canonical everywhere (settings, meta, ClickHouse); Windows ids are accepted on input and converted with the
/// embedded CLDR table (<see cref="WindowsZones"/>), so they work on Linux hosts with invariant globalization. Resolving a zone needs the
/// OS time zone database (tzdata on Linux; see <see cref="SelfCheck"/>).
/// </summary>
public static class KeelTimeZones
{
    public const string UtcId = "UTC";
    /// <summary>Longest accepted zone id (IANA ids are at most ~32 characters; Windows ids up to ~40).</summary>
    public const int MaxIdLength = 64;
    /// <summary>The non-UTC zone resolved by the startup self-check.</summary>
    public const string ProbeZone = "Europe/Berlin";

    /// <summary>The zone of <paramref name="id"/> (IANA or Windows id); null/empty ⇒ UTC; null when unknown or malformed.</summary>
    public static TimeZoneInfo? Find(string? id)
    {
        if (string.IsNullOrEmpty(id)) return TimeZoneInfo.Utc;
        return Normalize(id) is { } iana ? Lookup(iana) : null;
    }

    /// <summary>The canonical IANA id of <paramref name="id"/> (a Windows id is converted); null when it is malformed or unknown to
    /// this host's time zone database.</summary>
    public static string? Normalize(string? id)
    {
        id = id?.Trim();
        if (string.IsNullOrEmpty(id) || id.Length > MaxIdLength) return null;
        if (id is UtcId or "Etc/UTC" or "Etc/UCT" or "Etc/Zulu" or "Etc/GMT" or "GMT" or "UCT" or "Zulu" or "Universal" or "Etc/Universal")
            return UtcId;
        if (WindowsZones.ToIana(id) is { } fromWindows) id = fromWindows;
        else if (!IsIanaSyntax(id)) return null;
        if (id == "Etc/UTC") return UtcId;
        return Lookup(id) is null ? null : id;
    }

    /// <summary>The IANA id of a resolved zone (<c>UTC</c> for UTC; a Windows-only id is mapped when the table knows it).</summary>
    public static string IdOf(TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        if (zone == TimeZoneInfo.Utc || zone.Id is UtcId or "Etc/UTC") return UtcId;
        return zone.Id.Contains('/', StringComparison.Ordinal) ? zone.Id : WindowsZones.ToIana(zone.Id) ?? zone.Id;
    }

    /// <summary>IANA id shape: <c>Area/Location[/Sub]</c> or a short legacy id, letters, digits, <c>/ _ - +</c>.</summary>
    public static bool IsIanaSyntax(string id)
    {
        if (id.Length is 0 or > MaxIdLength || !char.IsAsciiLetter(id[0]) || id[^1] == '/') return false;
        foreach (var c in id)
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('/' or '_' or '-' or '+')) return false;
        return !id.Contains("//", StringComparison.Ordinal) && !id.Contains("..", StringComparison.Ordinal);
    }

    private static TimeZoneInfo? Lookup(string iana)
    {
        if (iana == UtcId) return TimeZoneInfo.Utc;
        if (TryFind(iana) is { } zone) return zone;
        // Windows hosts without ICU know only Windows ids.
        return OperatingSystem.IsWindows() && WindowsZones.ToWindows(iana) is { } windows ? TryFind(windows) : null;
    }

    /// <summary>Most ids remembered as unknown (the set is cleared when full, so it stays bounded).</summary>
    public const int MaxUnknownIds = 1024;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> UnknownIds = new(StringComparer.Ordinal);

    private static TimeZoneInfo? TryFind(string id)
    {
        // The OS lookup of an unknown id probes the time zone database every time (found zones are cached by the runtime).
        if (UnknownIds.ContainsKey(id)) return null;
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(id);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException or ArgumentException)
        {
            if (UnknownIds.Count >= MaxUnknownIds) UnknownIds.Clear();
            UnknownIds.TryAdd(id, 0);
            return null;
        }
    }

    /// <summary>UTC instant of the start of local day <paramref name="day"/> in <paramref name="zone"/>; a skipped (DST gap) midnight moves
    /// forward to the first valid local quarter hour.</summary>
    public static DateTimeOffset StartOfDay(DateOnly day, TimeZoneInfo zone) => FromLocal(day.ToDateTime(TimeOnly.MinValue), zone);

    /// <summary>The UTC instant of local wall time <paramref name="local"/> in <paramref name="zone"/>: a time in a DST gap moves forward to
    /// the first valid quarter hour, an ambiguous time (DST overlap) takes the earlier instant.</summary>
    public static DateTimeOffset FromLocal(DateTime local, TimeZoneInfo zone)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        var guard = 0;
        while (zone.IsInvalidTime(local) && guard++ < 24 * 4) local = local.AddMinutes(15);
        if (zone.IsAmbiguousTime(local))
        {
            var offsets = zone.GetAmbiguousTimeOffsets(local);
            var max = offsets.Max();
            return new DateTimeOffset(local - max, TimeSpan.Zero); // the larger offset = the earlier instant
        }
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone), TimeSpan.Zero);
    }

    /// <summary>
    /// Startup self-check: resolves <see cref="ProbeZone"/> and verifies a DST rule is present. Null when the time zone database works;
    /// otherwise an operator-facing message (install <c>tzdata</c> on Linux, or set <c>Keel:Time:RequireTimeZoneData=false</c> on UTC-only
    /// edge installs).
    /// </summary>
    public static string? SelfCheck()
    {
        var zone = TryFind(ProbeZone);
        if (zone is null)
            return $"Keel: the time zone database is missing or incomplete ('{ProbeZone}' cannot be resolved). Install the OS time zone data " +
                "(Debian/Ubuntu: apt-get install tzdata; Alpine: apk add tzdata; containers: see deploy/runtime/Dockerfile) or set " +
                "Keel:Time:RequireTimeZoneData=false for a UTC-only installation.";
        var winter = zone.GetUtcOffset(new DateTime(2026, 1, 15, 12, 0, 0, DateTimeKind.Utc));
        var summer = zone.GetUtcOffset(new DateTime(2026, 7, 15, 12, 0, 0, DateTimeKind.Utc));
        return winter == TimeSpan.FromHours(1) && summer == TimeSpan.FromHours(2) ? null
            : $"Keel: the time zone database returns wrong offsets for '{ProbeZone}' ({winter} / {summer}); update the OS tzdata package.";
    }
}
