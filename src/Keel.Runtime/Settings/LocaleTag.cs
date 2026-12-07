namespace Keel.Runtime.Settings;

/// <summary>
/// BCP-47 language tags of formatting locales (<c>ui.formatLocale</c>, <c>X-Keel-Format-Locale</c>): syntax only (no registry lookup;
/// hosts run with invariant globalization), at most <see cref="MaxLength"/> characters. A tag is a 2–3 letter language (ISO 639; the rare registered 5–8 letter subtags are not accepted),
/// then subtags of 1–8 letters or digits; it is returned in canonical case (<c>de-ch</c> → <c>de-CH</c>, <c>zh-hant-tw</c> → <c>zh-Hant-TW</c>).
/// </summary>
public static class LocaleTag
{
    public const int MaxLength = 35;

    public static bool IsValid(string? tag) => Normalize(tag) is not null;

    /// <summary>The canonical-case tag, or null when <paramref name="tag"/> is not a well-formed BCP-47 tag.</summary>
    public static string? Normalize(string? tag)
    {
        tag = tag?.Trim();
        if (string.IsNullOrEmpty(tag) || tag.Length > MaxLength) return null;
        var parts = tag.Replace('_', '-').Split('-');
        var language = parts[0];
        if (language.Length is < 2 or > 3 || !language.All(char.IsAsciiLetter)) return null;
        var result = new System.Text.StringBuilder(tag.Length);
        result.Append(language.ToLowerInvariant());
        var extension = false;
        for (var i = 1; i < parts.Length; i++)
        {
            var p = parts[i];
            if (p.Length is 0 or > 8 || !p.All(char.IsAsciiLetterOrDigit)) return null;
            result.Append('-');
            if (p.Length == 1) extension = true;
            if (!extension && i == 1 && p.Length == 4 && p.All(char.IsAsciiLetter))
                result.Append(char.ToUpperInvariant(p[0])).Append(p[1..].ToLowerInvariant());
            else if (!extension && p.Length == 2 && p.All(char.IsAsciiLetter))
                result.Append(p.ToUpperInvariant());
            else result.Append(p.ToLowerInvariant());
        }
        return parts[^1].Length == 1 ? null : result.ToString();
    }

    /// <summary>
    /// A formatting locale supplied by the client (<c>X-Keel-Format-Locale</c>, <c>Accept-Language</c>): the canonical tag reduced to
    /// language, script and region (variants and extensions dropped), or null when it is malformed or its language is not a known ISO 639
    /// code (<see cref="IsKnownLanguage"/>). Keeps the set of values a client can make the server resolve and cache small.
    /// </summary>
    public static string? FromClient(string? tag)
    {
        if (Normalize(tag) is not { } normalized) return null;
        var parts = normalized.Split('-');
        if (!IsKnownLanguage(parts[0])) return null;
        var result = new System.Text.StringBuilder(parts[0]);
        var i = 1;
        if (i < parts.Length && parts[i].Length == 4 && parts[i].All(char.IsAsciiLetter)) result.Append('-').Append(parts[i++]);
        if (i < parts.Length && ((parts[i].Length == 2 && parts[i].All(char.IsAsciiLetter)) || (parts[i].Length == 3 && parts[i].All(char.IsAsciiDigit))))
            result.Append('-').Append(parts[i]);
        return result.ToString();
    }

    /// <summary>True for an ISO 639-1 language code (plus the few 3-letter codes the locale rules know: fil, yue, haw).</summary>
    public static bool IsKnownLanguage(string? language) => language is not null && KnownLanguages.Contains(language);

    private static readonly HashSet<string> KnownLanguages = new(StringComparer.OrdinalIgnoreCase)
    {
        "aa", "ab", "ae", "af", "ak", "am", "an", "ar", "as", "av", "ay", "az", "ba", "be", "bg", "bi", "bm", "bn", "bo", "br", "bs",
        "ca", "ce", "ch", "co", "cr", "cs", "cu", "cv", "cy", "da", "de", "dv", "dz", "ee", "el", "en", "eo", "es", "et", "eu", "fa",
        "ff", "fi", "fj", "fo", "fr", "fy", "ga", "gd", "gl", "gn", "gu", "gv", "ha", "he", "hi", "ho", "hr", "ht", "hu", "hy", "hz",
        "ia", "id", "ie", "ig", "ii", "ik", "io", "is", "it", "iu", "ja", "jv", "ka", "kg", "ki", "kj", "kk", "kl", "km", "kn", "ko",
        "kr", "ks", "ku", "kv", "kw", "ky", "la", "lb", "lg", "li", "ln", "lo", "lt", "lu", "lv", "mg", "mh", "mi", "mk", "ml", "mn",
        "mr", "ms", "mt", "my", "na", "nb", "nd", "ne", "ng", "nl", "nn", "no", "nr", "nv", "ny", "oc", "oj", "om", "or", "os", "pa",
        "pi", "pl", "ps", "pt", "qu", "rm", "rn", "ro", "ru", "rw", "sa", "sc", "sd", "se", "sg", "si", "sk", "sl", "sm", "sn", "so",
        "sq", "sr", "ss", "st", "su", "sv", "sw", "ta", "te", "tg", "th", "ti", "tk", "tl", "tn", "to", "tr", "ts", "tt", "tw", "ty",
        "ug", "uk", "ur", "uz", "ve", "vi", "vo", "wa", "wo", "xh", "yi", "yo", "za", "zh", "zu", "iw", "fil", "yue", "haw",
    };
}
