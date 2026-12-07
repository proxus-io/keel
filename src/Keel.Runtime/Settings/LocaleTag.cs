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
}
