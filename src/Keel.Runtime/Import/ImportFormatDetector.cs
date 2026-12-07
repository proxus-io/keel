namespace Keel.Runtime.Import;

/// <summary>Profiles detected at inspect (defaults of the mapping options).</summary>
public sealed record DetectedFormats(NumberFormat Numbers, DateOrder Dates, bool AmbiguousNumbers);

/// <summary>
/// Detects the number and date profile of a file from its text cells (the first 1000 non-empty ones):
/// <list type="bullet">
/// <item>Numbers: unambiguous comma-decimal patterns (<c>12,5</c>, <c>1.234,56</c>, <c>1.234.567</c>) against dot-decimal ones; the
/// majority wins, with no evidence the formatting locale decides (<see cref="LocaleFormatRules"/>: de-DE, tr-TR ⇒ comma; en-GB, de-CH ⇒ dot). Only <c>1.234</c>-like values ⇒ <see cref="DetectedFormats.AmbiguousNumbers"/>.</item>
/// <item>Dates: a first component above 12 ⇒ dmy, a second above 12 ⇒ mdy, a 4-digit first component ⇒ ymd; otherwise the formatting
/// locale (en-US ⇒ mdy, en-GB/de/tr ⇒ dmy, ja/sv/en-CA ⇒ ymd).</item>
/// </list>
/// </summary>
public static class ImportFormatDetector
{
    /// <param name="locale">The caller's full BCP-47 formatting locale (de-CH, en-GB), not only the UI language.</param>
    public static DetectedFormats Detect(IEnumerable<string> texts, string locale)
    {
        int comma = 0, dot = 0, ambiguous = 0, dmy = 0, mdy = 0, ymd = 0;
        var seen = 0;
        foreach (var raw in texts)
        {
            if (seen++ >= 1000) break;
            var t = raw.Trim();
            if (t.Length is 0 or > 40) continue;
            if (!Date(t, ref dmy, ref mdy, ref ymd) && IsNumberLike(t)) Number(t, ref comma, ref dot, ref ambiguous);
        }
        var numbers = comma > dot ? NumberFormat.Comma : dot > comma ? NumberFormat.Dot
            : LocaleFormatRules.DecimalComma(locale) ? NumberFormat.Comma : NumberFormat.Dot;
        var dates = ymd > dmy && ymd > mdy ? DateOrder.Ymd
            : dmy > mdy ? DateOrder.Dmy
            : mdy > dmy ? DateOrder.Mdy
            : LocaleFormatRules.DateOrderOf(locale);
        return new DetectedFormats(numbers, dates, ambiguous > 0 && comma == 0 && dot == 0);
    }

    private static bool IsNumberLike(string t)
    {
        var start = t[0] is '-' or '+' ? 1 : 0;
        if (start >= t.Length || !char.IsAsciiDigit(t[start])) return false;
        var separators = 0;
        for (var i = start; i < t.Length; i++)
        {
            if (t[i] is '.' or ',') separators++;
            else if (!char.IsAsciiDigit(t[i])) return false;
        }
        return separators > 0;
    }

    private static void Number(string t, ref int comma, ref int dot, ref int ambiguous)
    {
        var commas = t.Count(c => c == ',');
        var dots = t.Count(c => c == '.');
        if (commas > 0 && dots > 0)
        {
            if (t.LastIndexOf(',') > t.LastIndexOf('.')) comma++; else dot++;
            return;
        }
        var sep = commas > 0 ? ',' : '.';
        var count = commas + dots;
        if (count > 1) { if (sep == '.') comma++; else dot++; return; } // repeated separator = grouping
        var fraction = t.Length - t.IndexOf(sep) - 1;
        if (fraction == 3 && t.IndexOf(sep) - (t[0] is '-' or '+' ? 1 : 0) <= 3) { ambiguous++; return; }
        if (sep == ',') comma++; else dot++;
    }

    /// <summary>Counts a date-like text (three digit groups, a 4-digit year first or last); false when the text is not date-like.</summary>
    private static bool Date(string t, ref int dmy, ref int mdy, ref int ymd)
    {
        var end = t.IndexOfAny([' ', 'T']);
        var date = end < 0 ? t : t[..end];
        var sep = date.IndexOfAny(['.', '/', '-']);
        if (sep <= 0) return false;
        var parts = date.Split(date[sep]);
        if (parts.Length != 3 || parts.Any(p => p.Length is 0 or > 4 || !p.All(char.IsAsciiDigit))) return false;
        if (parts[0].Length == 4) { if (date[sep] != '-') ymd++; return true; } // ISO is accepted in every profile
        if (parts[2].Length != 4 || parts[0].Length > 2 || parts[1].Length > 2) return false;
        if (int.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture) > 12) dmy++;
        else if (int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) > 12) mdy++;
        return true;
    }
}
