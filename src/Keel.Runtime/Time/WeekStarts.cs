namespace Keel.Runtime.Time;

/// <summary>
/// First day of the week: the <c>ui.weekStart</c> choices (<c>auto</c>, <c>mon</c>, <c>sun</c>, <c>sat</c>) and the CLDR default of a
/// formatting locale (<c>supplementalData weekData firstDay</c>, summarized: Sunday and Saturday regions are listed, Monday is the rest;
/// a language-only tag uses its most likely region, e.g. <c>en</c> → US, <c>ja</c> → JP, <c>ar</c> → EG).
/// </summary>
public static class WeekStarts
{
    public const string Auto = "auto", Monday = "mon", Sunday = "sun", Saturday = "sat";
    public static readonly string[] Choices = [Auto, Monday, Sunday, Saturday];

    private static readonly HashSet<string> SundayRegions = new(StringComparer.Ordinal)
    {
        "AG", "AS", "BD", "BR", "BS", "BT", "BW", "BZ", "CA", "CN", "CO", "DM", "DO", "ET", "GT", "GU", "HK", "HN", "ID", "IL", "IN",
        "JM", "JP", "KE", "KH", "KR", "LA", "MH", "MM", "MO", "MT", "MX", "MZ", "NI", "NP", "PA", "PE", "PH", "PK", "PR", "PT", "PY",
        "SA", "SG", "SV", "TH", "TT", "TW", "UM", "US", "VE", "VI", "WS", "YE", "ZA", "ZW",
    };

    private static readonly HashSet<string> SaturdayRegions = new(StringComparer.Ordinal)
    {
        "AE", "AF", "BH", "DJ", "DZ", "EG", "IQ", "IR", "JO", "KW", "LY", "OM", "QA", "SD", "SY",
    };

    private static readonly Dictionary<string, string> LikelyRegion = new(StringComparer.Ordinal)
    {
        ["en"] = "US", ["ja"] = "JP", ["zh"] = "CN", ["ko"] = "KR", ["he"] = "IL", ["ar"] = "EG", ["fa"] = "IR", ["pt"] = "BR",
        ["hi"] = "IN", ["th"] = "TH", ["id"] = "ID", ["bn"] = "BD", ["ur"] = "PK", ["km"] = "KH", ["lo"] = "LA", ["my"] = "MM",
        ["ne"] = "NP", ["am"] = "ET", ["sw"] = "KE", ["ps"] = "AF", ["dz"] = "BT",
    };

    /// <summary>The CLDR first day of the week of BCP-47 <paramref name="locale"/> (Monday when unknown).</summary>
    public static DayOfWeek FromLocale(string? locale)
    {
        if (string.IsNullOrEmpty(locale)) return DayOfWeek.Monday;
        string? region = null;
        var parts = locale.Split('-');
        for (var i = 1; i < parts.Length; i++)
        {
            if (parts[i].Length == 1) break; // extensions / private use
            if (parts[i].Length == 2 && char.IsAsciiLetter(parts[i][0])) { region = parts[i].ToUpperInvariant(); break; }
            if (parts[i].Length == 3 && char.IsAsciiDigit(parts[i][0])) break; // UN M.49 area: no single region
        }
        region ??= LikelyRegion.GetValueOrDefault(parts[0].ToLowerInvariant());
        if (region is null) return DayOfWeek.Monday;
        return SundayRegions.Contains(region) ? DayOfWeek.Sunday : SaturdayRegions.Contains(region) ? DayOfWeek.Saturday : DayOfWeek.Monday;
    }

    /// <summary>The day of a <c>ui.weekStart</c> choice; <c>auto</c> (or anything else) ⇒ from <paramref name="locale"/>.</summary>
    public static DayOfWeek Resolve(string? choice, string? locale) => choice switch
    {
        Monday => DayOfWeek.Monday,
        Sunday => DayOfWeek.Sunday,
        Saturday => DayOfWeek.Saturday,
        _ => FromLocale(locale),
    };

    /// <summary>The wire token of <paramref name="day"/> (<c>mon</c>, <c>sun</c>, <c>sat</c>; other days are written as <c>mon</c>).</summary>
    public static string Token(DayOfWeek day) => day switch
    {
        DayOfWeek.Sunday => Sunday,
        DayOfWeek.Saturday => Saturday,
        _ => Monday,
    };
}
