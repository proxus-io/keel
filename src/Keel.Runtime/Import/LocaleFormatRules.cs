namespace Keel.Runtime.Import;

/// <summary>
/// Decimal separator and numeric date order of a BCP-47 formatting locale, from a small embedded table (CLDR-derived): hosts run
/// with InvariantGlobalization, so <c>CultureInfo</c> data is not available. Used as the fallback of the import detector when a
/// file's cells give no evidence. Unknown tags fall back to dot / dmy; a bare <c>en</c> stays mdy (US) as before.
/// </summary>
public static class LocaleFormatRules
{
    /// <summary>Languages whose numbers use a decimal point (others: comma).</summary>
    private static readonly HashSet<string> DotLanguages = new(StringComparer.OrdinalIgnoreCase)
    {
        "en", "ja", "zh", "ko", "he", "iw", "th", "hi", "bn", "ta", "te", "mr", "gu", "kn", "ml", "pa", "ur", "ms", "fil", "tl", "ga",
        "mt", "sw", "ar", "fa", "my", "km", "lo", "ne", "si", "yue", "cy", "gd", "haw", "zu", "xh", "am", "ug", "ps",
    };

    /// <summary>Language-region pairs that differ from their language's rule.</summary>
    private static readonly Dictionary<string, bool> DecimalCommaByRegion = new(StringComparer.OrdinalIgnoreCase)
    {
        ["de-CH"] = false, ["de-LI"] = false, ["fr-CH"] = false, ["it-CH"] = false, ["rm-CH"] = false,
        ["es-MX"] = false, ["es-US"] = false, ["es-PR"] = false, ["es-GT"] = false, ["es-HN"] = false, ["es-NI"] = false,
        ["es-PA"] = false, ["es-SV"] = false, ["es-DO"] = false, ["es-PE"] = false,
        ["en-ZA"] = true, ["en-DK"] = true, ["en-SE"] = true, ["en-FI"] = true, ["en-NL"] = true, ["en-BE"] = true, ["en-DE"] = true,
        ["en-AT"] = true, ["en-SI"] = true, ["ar-DZ"] = true, ["ar-MA"] = true, ["ar-TN"] = true, ["ar-LY"] = true,
    };

    /// <summary>Languages whose numeric dates are year-month-day (others: day-month-year).</summary>
    private static readonly HashSet<string> YmdLanguages = new(StringComparer.OrdinalIgnoreCase)
    {
        "ja", "zh", "ko", "hu", "lt", "sv", "mn", "fa", "eu", "yue",
    };

    private static readonly Dictionary<string, DateOrder> DateOrderByRegion = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en"] = DateOrder.Mdy, ["en-US"] = DateOrder.Mdy, ["en-PH"] = DateOrder.Mdy, ["en-PR"] = DateOrder.Mdy, ["en-UM"] = DateOrder.Mdy,
        ["en-AS"] = DateOrder.Mdy, ["en-GU"] = DateOrder.Mdy, ["en-VI"] = DateOrder.Mdy, ["en-MH"] = DateOrder.Mdy, ["es-US"] = DateOrder.Mdy,
        ["en-CA"] = DateOrder.Ymd, ["fr-CA"] = DateOrder.Ymd, ["en-ZA"] = DateOrder.Ymd, ["sv-FI"] = DateOrder.Dmy,
    };

    /// <summary>
    /// The language and region subtags of a BCP-47 tag ("de-CH-u-nu-latn" → de, CH; "zh-Hant-TW" → zh, TW); null when the tag is
    /// syntactically unusable.
    /// </summary>
    public static (string Language, string? Region)? Parse(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag) || tag.Length > 35) return null;
        var parts = tag.Trim().Replace('_', '-').Split('-');
        var language = parts[0];
        if (language.Length is < 2 or > 3 || !language.All(char.IsAsciiLetter)) return null;
        string? region = null;
        for (var i = 1; i < parts.Length; i++)
        {
            var p = parts[i];
            if (p.Length == 1) break; // extensions (-u-, -x-) end the part that matters
            if ((p.Length == 2 && p.All(char.IsAsciiLetter)) || (p.Length == 3 && p.All(char.IsAsciiDigit))) { region = p.ToUpperInvariant(); break; }
        }
        return (language.ToLowerInvariant(), region);
    }

    /// <summary>Does <paramref name="tag"/> write decimals with a comma (de-DE, tr-TR, fr-FR: true; en-GB, de-CH, ja: false)?</summary>
    public static bool DecimalComma(string? tag)
    {
        if (Parse(tag) is not { } parsed) return false;
        var (language, region) = parsed;
        if (region is not null && DecimalCommaByRegion.TryGetValue($"{language}-{region}", out var comma)) return comma;
        return !DotLanguages.Contains(language);
    }

    /// <summary>Numeric date order of <paramref name="tag"/> (en-US: mdy, en-GB/de/tr: dmy, ja/sv/en-CA: ymd).</summary>
    public static DateOrder DateOrderOf(string? tag)
    {
        if (Parse(tag) is not { } parsed) return DateOrder.Dmy;
        var (language, region) = parsed;
        if (DateOrderByRegion.TryGetValue(region is null ? language : $"{language}-{region}", out var order)) return order;
        if (region is null && language == "en") return DateOrder.Mdy;
        return YmdLanguages.Contains(language) ? DateOrder.Ymd : DateOrder.Dmy;
    }
}
