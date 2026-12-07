using System.Globalization;
using Keel.Metadata;
using Keel.Runtime.Import;

namespace Keel.Runtime.I18n;

/// <summary>
/// Server-side formatting of values for one reader (notification texts, alarm messages, e-mails): numbers with the decimal and group
/// separators of the reader's formatting locale, date-times in the reader's zone and the locale's numeric date order, enums by their
/// translated caption. Hosts run with InvariantGlobalization, so the separators and date orders come from the embedded
/// <see cref="LocaleFormatRules"/> table (24-hour times everywhere except US English). Values are stored typed (invariant text of the
/// member's <see cref="DataType"/>) and formatted only when read.
/// </summary>
public sealed class ReaderFormat(string? formatLocale, TimeZoneInfo zone, TextSource? text = null)
{
    public static ReaderFormat Invariant { get; } = new(null, TimeZoneInfo.Utc);

    private readonly bool _comma = LocaleFormatRules.DecimalComma(formatLocale);
    private readonly DateOrder _order = formatLocale is null ? DateOrder.Ymd : LocaleFormatRules.DateOrderOf(formatLocale);
    private readonly bool _twelveHour = LocaleFormatRules.Parse(formatLocale) is ("en", null or "US");

    public TimeZoneInfo Zone { get; } = zone ?? TimeZoneInfo.Utc;

    /// <summary>A number with at most (<paramref name="fixedDecimals"/>: exactly) <paramref name="decimals"/> fraction digits and grouped thousands.</summary>
    public string Number(double value, int decimals = 3, bool fixedDecimals = false)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) return value.ToString(CultureInfo.InvariantCulture);
        var places = Math.Clamp(decimals, 0, 10);
        var text = Math.Round(value, places).ToString("#,0." + new string(fixedDecimals ? '0' : '#', places), CultureInfo.InvariantCulture);
        if (text.EndsWith('.')) text = text[..^1];
        return _comma ? string.Create(text.Length, text, static (span, t) =>
        {
            for (var i = 0; i < t.Length; i++) span[i] = t[i] switch { ',' => '.', '.' => ',', var c => c };
        }) : text;
    }

    /// <summary>A local date in the locale's numeric order.</summary>
    public string Date(DateOnly day)
    {
        var sep = _order == DateOrder.Ymd ? "-" : _comma ? "." : "/";
        var inv = CultureInfo.InvariantCulture;
        return _order switch
        {
            DateOrder.Mdy => day.ToString("MM/dd/yyyy", inv),
            DateOrder.Ymd => day.ToString("yyyy-MM-dd", inv),
            _ => day.ToString("dd" + sep + "MM" + sep + "yyyy", inv),
        };
    }

    /// <summary>An instant as local date and time in <see cref="Zone"/>.</summary>
    public string DateTime(DateTimeOffset instant)
    {
        var local = TimeZoneInfo.ConvertTime(instant, Zone);
        var time = _twelveHour ? local.ToString("h:mm tt", CultureInfo.InvariantCulture) : local.ToString("HH:mm", CultureInfo.InvariantCulture);
        return Date(DateOnly.FromDateTime(local.DateTime)) + " " + time;
    }

    /// <summary>
    /// The stored invariant text of a member value (<c>TypedValue.ToString()</c>) formatted for the reader: numbers, dates, date-times,
    /// booleans and enums; other types unchanged. Unparseable text is returned as is.
    /// </summary>
    public string Value(MemberDescriptor member, string? stored)
    {
        ArgumentNullException.ThrowIfNull(member);
        if (stored is null or "NULL") return "";
        var inv = CultureInfo.InvariantCulture;
        switch (member.DataType)
        {
            case DataType.Int32 or DataType.Int64:
                return long.TryParse(stored, NumberStyles.Integer, inv, out var l) ? Number(l, 0) : stored;
            case DataType.Decimal or DataType.Double:
                return double.TryParse(stored, NumberStyles.Float, inv, out var d) ? Number(d, member.Scale ?? 3) : stored;
            case DataType.Date:
                return DateOnly.TryParseExact(stored, "yyyy-MM-dd", inv, DateTimeStyles.None, out var day) ? Date(day) : stored;
            case DataType.DateTime:
                return DateTimeOffset.TryParse(stored, inv, DateTimeStyles.RoundtripKind, out var at) ? DateTime(at) : stored;
            case DataType.Boolean:
                return stored == "true" ? text?.Find("keel.common.yes") ?? "yes" : text?.Find("keel.common.no") ?? "no";
            case DataType.Enum:
                if (long.TryParse(stored, NumberStyles.Integer, inv, out var e) && member.EnumValues.FirstOrDefault(v => v.Value == e) is { } value)
                    return text?.Enum(member.Id, value) ?? value.Caption;
                return stored;
            default:
                return stored;
        }
    }
}
