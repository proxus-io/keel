using System.Globalization;
using System.Text;
using Keel.Runtime.Text;

namespace Keel.Runtime.Import;

/// <summary>Number profile of a file: <see cref="Dot"/> = <c>1,234.56</c>, <see cref="Comma"/> = <c>1.234,56</c>.</summary>
public enum NumberFormat : byte { Dot, Comma }

/// <summary>Component order of non-ISO dates.</summary>
public enum DateOrder : byte { Dmy, Mdy, Ymd }

/// <summary>
/// Culture-aware text parsing without <see cref="CultureInfo"/> (hosts run with invariant globalization): the number and date profiles
/// are explicit options. ISO dates and invariant numbers are always accepted, so Keel's own exports round-trip in every profile.
/// </summary>
public static class CellParser
{
    private static bool IsSpaceGroup(char c) => c is ' ' or ' ' or ' ' or '\'';

    /// <summary>
    /// A decimal in the profile: optional sign; the profile's group separator (and spaces, NBSP, U+202F, <c>'</c>) only between valid
    /// 3-digit groups; one decimal separator. A value invalid in the profile but unambiguous as invariant (no grouping, one <c>.</c>, an
    /// integer part longer than 3 digits or a fraction that is not exactly 3 digits) is accepted; so is invariant exponent notation.
    /// <c>%</c> and currency symbols are rejected.
    /// </summary>
    public static bool TryDecimal(string text, NumberFormat format, out decimal value)
    {
        value = 0;
        if (text.Length == 0 || text.Length > 64) return false;
        var (dec, group) = format == NumberFormat.Comma ? (',', '.') : ('.', ',');
        if (Normalize(text, dec, group) is { } normalized
            && decimal.TryParse(normalized, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value))
            return true;
        if (format == NumberFormat.Comma && InvariantFallback(text)
            && decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value))
            return true;
        if ((text.Contains('E') || text.Contains('e'))
            && double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) && Math.Abs(d) < 7.9e27)
        {
            value = (decimal)d;
            return true;
        }
        return false;
    }

    /// <summary><c>1234.5</c> in a comma profile: unambiguous when there is no grouping and the dot cannot be a thousands separator.</summary>
    private static bool InvariantFallback(string text)
    {
        var s = text.AsSpan().TrimStart("+-");
        var dot = s.IndexOf('.');
        if (dot < 0 || s.LastIndexOf('.') != dot || s.Contains(',')) return false;
        foreach (var c in s)
            if (c != '.' && !char.IsAsciiDigit(c)) return false;
        return dot > 3 || s.Length - dot - 1 != 3 || dot == 0;
    }

    /// <summary>The invariant form (<c>-1234.56</c>) of a profile number, or null when the text is not valid in the profile.</summary>
    private static string? Normalize(string text, char dec, char group)
    {
        var sb = new StringBuilder(text.Length);
        var i = 0;
        if (text[0] is '-' or '+') { if (text[0] == '-') sb.Append('-'); i = 1; }
        var groups = 0;
        var digitsInGroup = 0;
        var grouped = false;
        var integerDigits = 0;
        for (; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsAsciiDigit(c)) { sb.Append(c); digitsInGroup++; integerDigits++; continue; }
            if (c == group || IsSpaceGroup(c))
            {
                if (digitsInGroup == 0 || (grouped && digitsInGroup != 3) || (!grouped && digitsInGroup > 3)) return null;
                grouped = true;
                groups++;
                digitsInGroup = 0;
                continue;
            }
            if (c == dec) break;
            return null;
        }
        if (integerDigits == 0 && (i >= text.Length || text[i] != dec)) return null;
        if (grouped && digitsInGroup != 3) return null;
        if (i < text.Length)
        {
            sb.Append('.');
            var fraction = 0;
            for (i++; i < text.Length; i++)
            {
                if (!char.IsAsciiDigit(text[i])) return null;
                sb.Append(text[i]);
                fraction++;
            }
            if (fraction == 0 && integerDigits == 0) return null;
        }
        _ = groups;
        return sb.ToString();
    }

    /// <summary>An integer in the profile (a zero fraction such as <c>12,00</c> is accepted).</summary>
    public static bool TryInteger(string text, NumberFormat format, out long value)
    {
        value = 0;
        if (!TryDecimal(text, format, out var d) || d != decimal.Truncate(d) || d < long.MinValue || d > long.MaxValue) return false;
        value = (long)d;
        return true;
    }

    private static readonly string[] TrueWords = ["true", "1", "yes", "y", "x", "evet", "e", "doğru", "dogru"];
    private static readonly string[] FalseWords = ["false", "0", "no", "n", "hayır", "hayir", "h", "yanlış", "yanlis"];

    /// <summary>English and Turkish yes / no words, folded (case-insensitive with Turkish İ / I).</summary>
    public static bool TryBoolean(string text, out bool value)
    {
        var folded = KeelText.Fold(text).Replace('ı', 'i');
        value = Array.IndexOf(TrueWords, folded) >= 0 || Array.IndexOf(TrueWords, KeelText.Fold(text)) >= 0;
        return value || Array.IndexOf(FalseWords, folded) >= 0 || Array.IndexOf(FalseWords, KeelText.Fold(text)) >= 0;
    }

    /// <summary>
    /// A date: ISO <c>yyyy-MM-dd</c> always, else the profile order with <c>.</c>, <c>/</c> or <c>-</c> and a 4-digit year (2-digit years
    /// are rejected). A trailing time of 00:00[:00] is allowed.
    /// </summary>
    public static bool TryDate(string text, DateOrder order, out DateOnly value)
    {
        value = default;
        var (date, time) = SplitTime(text);
        if (time is not null && (!TryTime(time, out var t) || t != TimeSpan.Zero)) return false;
        return TryDatePart(date, order, out value);
    }

    /// <summary>
    /// A timestamp: ISO 8601 with an offset or <c>Z</c>; otherwise a date (ISO or profile) with an optional <c>HH:mm[:ss]</c>, taken as
    /// local time in <paramref name="zone"/>. Invalid and ambiguous local times (DST changes) are rejected.
    /// </summary>
    public static bool TryDateTime(string text, DateOrder order, TimeZoneInfo zone, out DateTimeOffset value)
    {
        value = default;
        if (HasOffset(text) && Query.OperandConverter.TryParseDateTime(text, out value)) return true;
        var (date, time) = SplitTime(text);
        var t = TimeSpan.Zero;
        if (time is not null && !TryTime(time, out t)) return false;
        if (!TryDatePart(date, order, out var d)) return false;
        return TryLocal(d.ToDateTime(TimeOnly.MinValue) + t, zone, out value);
    }

    /// <summary>A local wall-clock time in <paramref name="zone"/> as UTC; false for DST gaps and overlaps.</summary>
    public static bool TryLocal(DateTime local, TimeZoneInfo zone, out DateTimeOffset value)
    {
        value = default;
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local) || zone.IsAmbiguousTime(local)) return false;
        value = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone), TimeSpan.Zero);
        return true;
    }

    /// <summary>Excel serial date (1900 system with the Lotus leap-year bug, or 1904). Serial 60 (1900-02-29) does not exist.</summary>
    public static bool TrySerial(double serial, bool date1904, out DateTime value)
    {
        value = default;
        if (!double.IsFinite(serial) || serial < 0 || serial > 2_958_465) return false;
        var days = Math.Floor(serial);
        DateTime origin;
        if (date1904) origin = new DateTime(1904, 1, 1);
        else if (days == 60) return false;
        else origin = days < 60 ? new DateTime(1899, 12, 31) : new DateTime(1899, 12, 30);
        if (!date1904 && days == 0) return false;
        var ticks = (long)Math.Round((serial - days) * TimeSpan.TicksPerDay / TimeSpan.TicksPerSecond) * TimeSpan.TicksPerSecond;
        value = origin.AddDays(days).AddTicks(ticks);
        return true;
    }

    private static bool HasOffset(string text)
    {
        if (text.Length < 11 || text[4] != '-' || text[7] != '-' || text[10] is not ('T' or ' ')) return false;
        if (text.EndsWith('Z') || text.EndsWith('z')) return true;
        var tail = text.AsSpan(11);
        var sign = tail.LastIndexOfAny('+', '-');
        return sign > 0 && tail.Length - sign == 6 && tail[sign + 3] == ':';
    }

    private static (string Date, string? Time) SplitTime(string text)
    {
        var t = text.IndexOfAny([' ', 'T']);
        return t < 0 ? (text, null) : (text[..t], text[(t + 1)..].Trim());
    }

    private static bool TryTime(string text, out TimeSpan value)
    {
        value = default;
        var parts = text.Split(':');
        if (parts.Length is < 2 or > 3) return false;
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var h) || h > 23) return false;
        if (parts[1].Length != 2 || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var m) || m > 59) return false;
        double s = 0;
        if (parts.Length == 3 && (!double.TryParse(parts[2], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out s) || s >= 60)) return false;
        value = new TimeSpan(h, m, 0) + TimeSpan.FromSeconds(s);
        return true;
    }

    private static bool TryDatePart(string text, DateOrder order, out DateOnly value)
    {
        value = default;
        if (text.Length == 10 && text[4] == '-' && text[7] == '-')
            return DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
        var separator = text.IndexOfAny(['.', '/', '-']);
        if (separator < 0) return false;
        var parts = text.Split(text[separator]);
        if (parts.Length != 3 || parts.Any(p => p.Length is 0 or > 4 || !p.All(char.IsAsciiDigit))) return false;
        var (y, mo, d) = order switch
        {
            DateOrder.Mdy => (parts[2], parts[0], parts[1]),
            DateOrder.Ymd => (parts[0], parts[1], parts[2]),
            _ => (parts[2], parts[1], parts[0]),
        };
        if (y.Length != 4 || mo.Length > 2 || d.Length > 2) return false;
        var (year, month, day) = (int.Parse(y, CultureInfo.InvariantCulture), int.Parse(mo, CultureInfo.InvariantCulture), int.Parse(d, CultureInfo.InvariantCulture));
        if (year < 1 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month)) return false;
        value = new DateOnly(year, month, day);
        return true;
    }

    /// <summary>The pattern of a date order for messages (<c>dd.mm.yyyy</c>).</summary>
    public static string Pattern(DateOrder order) => order switch
    {
        DateOrder.Mdy => "mm/dd/yyyy",
        DateOrder.Ymd => "yyyy-mm-dd",
        _ => "dd.mm.yyyy",
    };

    public static string Name(NumberFormat f) => f == NumberFormat.Comma ? "comma" : "dot";
    public static string Name(DateOrder o) => o switch { DateOrder.Mdy => "mdy", DateOrder.Ymd => "ymd", _ => "dmy" };
    public static NumberFormat? ParseNumberFormat(string? s) => s switch { "comma" => NumberFormat.Comma, "dot" => NumberFormat.Dot, _ => null };
    public static DateOrder? ParseDateOrder(string? s) => s switch { "dmy" => DateOrder.Dmy, "mdy" => DateOrder.Mdy, "ymd" => DateOrder.Ymd, _ => null };
}
