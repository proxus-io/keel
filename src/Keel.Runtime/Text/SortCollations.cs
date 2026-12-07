namespace Keel.Runtime.Text;

/// <summary>
/// User-facing sort order: which PostgreSQL ICU collation sorts text for a formatting locale. PostgreSQL creates one ICU collation per
/// ICU locale at <c>initdb</c> (<c>de-x-icu</c>, <c>de-CH-x-icu</c>, <c>tr-x-icu</c>, <c>und-x-icu</c> = the CLDR root order); the
/// host reads the available names once from <c>pg_collation</c>. The most specific available collation of the locale wins (region,
/// then language), then the root order; without ICU support (no <c>und-x-icu</c>) text sorts in code point order. Only ORDER BY uses it:
/// equality, uniqueness and filters stay in code point order (<see cref="KeelText"/>).
/// </summary>
public static class SortCollations
{
    /// <summary>Setting <c>ui.sortOrder</c> value: sort by the formatting locale's collation (default).</summary>
    public const string Locale = "locale";
    /// <summary>Setting <c>ui.sortOrder</c> value: Unicode code point order (<c>"C"</c>: uppercase before lowercase, accented after Z).</summary>
    public const string CodePoint = "codepoint";
    /// <summary>The CLDR root collation (language-neutral).</summary>
    public const string Root = "und-x-icu";

    /// <summary>The collation for <paramref name="locale"/> (BCP-47) among <paramref name="available"/>, or null for code point order.</summary>
    public static string? For(string? locale, IReadOnlySet<string> available)
    {
        ArgumentNullException.ThrowIfNull(available);
        if (available.Count == 0) return null;
        if (!string.IsNullOrEmpty(locale) && locale.Length <= 35)
        {
            var parts = locale.Split('-');
            // language-script-region, language-region, language-script, language
            for (var n = Math.Min(parts.Length, 3); n >= 1; n--)
            {
                var name = string.Join('-', parts, 0, n) + "-x-icu";
                if (available.Contains(name)) return name;
            }
            if (parts.Length == 3 && available.Contains(parts[0] + "-" + parts[2] + "-x-icu")) return parts[0] + "-" + parts[2] + "-x-icu";
        }
        return available.Contains(Root) ? Root : null;
    }
}
