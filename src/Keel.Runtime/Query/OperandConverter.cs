using System.Globalization;
using Keel.Criteria;
using Keel.Metadata;

namespace Keel.Runtime.Query;

/// <summary>
/// Converts criteria operands (literals and variables) to the typed value of the member they are compared with.
/// Shared by the SQL compiler and the in-memory evaluator so both see exactly the same values.
/// <list type="bullet">
/// <item>String: JSON string. Int32/Int64/Decimal/Double: JSON number (invariant text, range-checked).</item>
/// <item>Boolean: JSON boolean. Guid: string. DateTime: ISO-8601 string (no offset ⇒ UTC), truncated to whole microseconds —
/// the precision of PostgreSQL <c>timestamptz</c> — so the SQL parameter and the in-memory evaluator compare the same instant.
/// Date: "yyyy-MM-dd".</item>
/// <item>Enum: number (declared value) or string (declared name, ordinal match).</item>
/// <item>Variables: currentUserId/currentTenantId ⇒ Guid; now ⇒ DateTime (Date: today); today ⇒ Date, the local date in the anchor zone (DateTime: the UTC instant of that local midnight).</item>
/// <item>NULL literals are rejected: use isNull / isNotNull.</item>
/// </list>
/// </summary>
public static class OperandConverter
{
    public static TypedValue Convert(Operand operand, ResolvedField field, CriteriaContext context)
    {
        var member = field.Leaf;
        return operand.Kind switch
        {
            OperandKind.Null => throw new KeelQueryException($"Null cannot be compared with field '{field.Path}'; use isNull or isNotNull."),
            OperandKind.Variable => FromVariable(operand.Text ?? "", field, context),
            OperandKind.Boolean => member.DataType == DataType.Boolean ? TypedValue.Boolean(operand.Boolean) : throw Expected(field),
            OperandKind.Number => FromNumber(operand.Text ?? "", field),
            OperandKind.String => FromString(operand.Text ?? "", field),
            _ => throw Expected(field),
        };
    }

    private static TypedValue FromVariable(string name, ResolvedField field, CriteriaContext ctx)
    {
        var type = field.DataType;
        return name switch
        {
            CriteriaVariables.CurrentUserId when type == DataType.Guid => TypedValue.Guid(ctx.UserId),
            CriteriaVariables.CurrentTenantId when type == DataType.Guid => TypedValue.Guid(ctx.TenantId),
            CriteriaVariables.Now when type == DataType.DateTime => TypedValue.DateTime(TruncateToMicroseconds(ctx.NowUtc)),
            CriteriaVariables.Now when type == DataType.Date => TypedValue.Date(ctx.Today),
            CriteriaVariables.Today when type == DataType.Date => TypedValue.Date(ctx.Today),
            CriteriaVariables.Today when type == DataType.DateTime =>
                TypedValue.DateTime(ctx.TodayStartUtc),
            CriteriaVariables.CurrentUserId or CriteriaVariables.CurrentTenantId or CriteriaVariables.Now or CriteriaVariables.Today =>
                throw new KeelQueryException($"Variable '{name}' cannot be used with field '{field.Path}'."),
            _ => throw new KeelQueryException($"Unknown variable '{name}'."),
        };
    }

    private static TypedValue FromNumber(string text, ResolvedField field)
    {
        var inv = CultureInfo.InvariantCulture;
        switch (field.DataType)
        {
            case DataType.Int32:
                return int.TryParse(text, NumberStyles.AllowLeadingSign, inv, out var i) ? TypedValue.Int32(i) : throw Expected(field, "an integer");
            case DataType.Int64:
                return long.TryParse(text, NumberStyles.AllowLeadingSign, inv, out var l) ? TypedValue.Int64(l) : throw Expected(field, "an integer");
            case DataType.Decimal:
                return decimal.TryParse(text, NumberStyles.Float, inv, out var d) ? TypedValue.Decimal(d) : throw Expected(field, "a number");
            case DataType.Double:
                return double.TryParse(text, NumberStyles.Float, inv, out var x) && double.IsFinite(x) ? TypedValue.Double(x) : throw Expected(field, "a number");
            case DataType.Enum:
                if (long.TryParse(text, NumberStyles.AllowLeadingSign, inv, out var e))
                    foreach (var v in field.Leaf.EnumValues)
                        if (v.Value == e) return TypedValue.Enum((int)e);
                throw Expected(field, "a declared enum value");
            default:
                throw Expected(field);
        }
    }

    private static TypedValue FromString(string text, ResolvedField field)
    {
        var inv = CultureInfo.InvariantCulture;
        switch (field.DataType)
        {
            case DataType.String:
                return Text.KeelText.IsStorable(text) ? TypedValue.String(text) : throw new KeelQueryException(Text.KeelText.NotStorableMessage);
            case DataType.Guid:
                return Guid.TryParse(text, out var g) ? TypedValue.Guid(g) : throw Expected(field, "a GUID");
            case DataType.DateTime:
                return TryParseDateTime(text, out var dt)
                    ? TypedValue.DateTime(TruncateToMicroseconds(dt))
                    : throw Expected(field, "an ISO-8601 date-time");
            case DataType.Date:
                return DateOnly.TryParseExact(text, "yyyy-MM-dd", inv, DateTimeStyles.None, out var date)
                    ? TypedValue.Date(date) : throw Expected(field, "a date (yyyy-MM-dd)");
            case DataType.Enum:
                foreach (var v in field.Leaf.EnumValues)
                    if (string.Equals(v.Name, text, StringComparison.Ordinal)) return TypedValue.Enum((int)v.Value);
                throw Expected(field, "a declared enum value");
            default:
                throw Expected(field);
        }
    }

    /// <summary>
    /// Drops sub-microsecond ticks (UTC). PostgreSQL stores microseconds and Npgsql truncates a finer parameter, so without this
    /// <c>x = '…:55.8196761Z'</c> would match a row stored as <c>…:55.819676</c> in SQL but not in the evaluator.
    /// </summary>
    public static DateTimeOffset TruncateToMicroseconds(DateTimeOffset value)
    {
        var ticks = value.UtcTicks;
        return new DateTimeOffset(ticks - ticks % 10, TimeSpan.Zero);
    }

    /// <summary>ISO-8601 (round-trip) parsing; a value without an offset is taken as UTC. Result is UTC.</summary>
    public static bool TryParseDateTime(string text, out DateTimeOffset value)
    {
        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AllowWhiteSpaces, out var v)
            && text.Length >= 10 && text[4] == '-' && text[7] == '-')
        {
            value = v.ToUniversalTime();
            return true;
        }
        value = default;
        return false;
    }

    private static KeelQueryException Expected(ResolvedField field, string? what = null) =>
        new($"Invalid value for field '{field.Path}': expected {what ?? Describe(field.Leaf)}.");

    private static string Describe(MemberDescriptor m) => m.DataType switch
    {
        DataType.String or DataType.Json => "a string",
        DataType.Int32 or DataType.Int64 => "an integer",
        DataType.Decimal or DataType.Double => "a number",
        DataType.Boolean => "a boolean",
        DataType.Guid => "a GUID",
        DataType.DateTime => "an ISO-8601 date-time",
        DataType.Date => "a date (yyyy-MM-dd)",
        DataType.Enum => "a declared enum value",
        _ => "a value",
    };
}
