using System.Globalization;
using Keel.Metadata;
using Keel.Runtime.I18n;
using Keel.Runtime.Text;

namespace Keel.Runtime.Data;

/// <summary>
/// The annotation rules of one member value (row value convention of <see cref="Query.TypedValue"/>): required / not null,
/// [StringLength]/[MaxLength], [Range], decimal precision and scale, storable text. Shared by the body reader (client values)
/// and the session commit (every value written, including values set by server code).
/// </summary>
public static class MemberRules
{
    public static string RequiredMessage(MemberDescriptor m) => Format(new(MessageCodes.Required), m, null);

    public static string RangeMessage(MemberDescriptor m) => Format(Ranged(m), m, null);

    /// <summary>Null when <paramref name="value"/> satisfies the member's annotations, else the message (English, or through
    /// <paramref name="text"/>: <c>msg:keel.validation.*</c> with the member's translated caption).
    /// <paramref name="isNew"/>: a non-nullable Guid/DateTime/Date member still at its CLR default counts as missing.</summary>
    public static string? Check(MemberDescriptor m, object? value, bool isNew, TextSource? text = null) =>
        Violation(m, value, isNew) is { } v ? Format(v, m, text) : null;

    /// <summary>The failed rule as a message code with its numeric arguments (invariant), or null.</summary>
    public static MemberViolation? Violation(MemberDescriptor m, object? value, bool isNew)
    {
        if (value is null)
            return m.IsNullable && !m.IsRequired ? null : new(m.IsRequired ? MessageCodes.Required : MessageCodes.NotNull);
        if (isNew && !m.IsKey && !m.IsNullable && IsClrDefault(m.DataType, value)) return new(MessageCodes.Required);
        switch (value)
        {
            case string s:
                if (m.IsRequired && string.IsNullOrWhiteSpace(s)) return new(MessageCodes.Required);
                if (!KeelText.IsStorable(s)) return new(MessageCodes.NotStorable);
                if (m.DataType == DataType.String && m.MaxLength is { } max && s.Length > max)
                    return new(MessageCodes.MaxLength, Max: max.ToString(CultureInfo.InvariantCulture));
                if (m.TimeZone && Time.KeelTimeZones.Normalize(s) is var iana && iana != s)
                    return new(MessageCodes.TimeZone, Max: iana is null ? "" : " ('" + iana + "')");
                if (m.WorkCalendar && !Time.WorkCalendar.IsValidName(s)) return new(MessageCodes.WorkCalendarName);
                return null;
            case int i when m.DataType != DataType.Enum: return Range(m, i);
            case long l: return Range(m, l);
            case double d: return double.IsFinite(d) ? Range(m, d) : new(MessageCodes.Finite);
            case decimal dec:
                var scale = m.Scale ?? 4;
                var precision = m.Precision ?? 18;
                if (decimal.Round(dec, scale) != dec) return new(MessageCodes.Scale, Scale: scale.ToString(CultureInfo.InvariantCulture));
                var limit = 1m;
                for (var k = 0; k < precision - scale; k++) limit *= 10m;
                if (Math.Abs(dec) >= limit) return new(MessageCodes.OutOfRange);
                return Range(m, (double)dec);
            default: return null;
        }
    }

    /// <summary>The message of <paramref name="v"/>: <c>{member}</c> is the translated caption (else the member name).</summary>
    public static string Format(MemberViolation v, MemberDescriptor m, TextSource? text)
    {
        var member = text?.MemberInMessage(m) ?? m.Name;
        var template = text?.Find(TextSource.Keys.Message(v.Code)) ?? MessageCodes.Template(v.Code);
        return TextSource.Format(template, [("member", member), ("max", v.Max ?? ""), ("min", v.Min ?? ""), ("scale", v.Scale ?? "")]);
    }

    /// <summary>A Guid / DateTime / Date value still at its CLR default: "not set yet" on a new object (shown as empty by <c>/new</c>).</summary>
    public static bool IsUnset(MemberDescriptor m, object? value) => value is not null && !m.IsKey && IsClrDefault(m.DataType, value);

    private static bool IsClrDefault(DataType type, object value) => type switch
    {
        DataType.Guid => value is Guid g && g == Guid.Empty,
        DataType.DateTime => value is DateTimeOffset t && t == default,
        DataType.Date => value is DateOnly d && d == default,
        _ => false,
    };

    private static MemberViolation Ranged(MemberDescriptor m) => new(MessageCodes.Range,
        Min: m.RangeMin?.ToString(CultureInfo.InvariantCulture) ?? "-∞", Max: m.RangeMax?.ToString(CultureInfo.InvariantCulture) ?? "∞");

    private static MemberViolation? Range(MemberDescriptor m, double value) =>
        (m.RangeMin is { } min && value < min) || (m.RangeMax is { } max && value > max) ? Ranged(m) : null;
}

/// <summary>A failed member annotation: <see cref="MessageCodes"/> code and its invariant numeric arguments.</summary>
public readonly record struct MemberViolation(string Code, string? Max = null, string? Min = null, string? Scale = null);
