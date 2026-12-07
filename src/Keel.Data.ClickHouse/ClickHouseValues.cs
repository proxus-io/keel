using System.Globalization;
using System.Text;
using System.Text.Json;
using Keel.Metadata;
using Keel.Runtime.Query;

namespace Keel.Data.ClickHouse;

/// <summary>Text forms of typed values for ClickHouse HTTP parameters and conversion of JSON result cells.</summary>
public static class ClickHouseValues
{
    /// <summary>
    /// Formats a parameter value as ClickHouse parses <c>param_*</c> arguments (TSV "Escaped" text matching the placeholder
    /// type of the dialect): NULL ⇒ <c>\N</c>; strings escape backslash, tab, LF, CR, NUL; DateTime64(3, 'UTC') ⇒
    /// <c>yyyy-MM-dd HH:mm:ss.fff</c> (UTC); Date32 ⇒ <c>yyyy-MM-dd</c>; decimals/doubles invariant; Bool ⇒ true/false.
    /// </summary>
    public static string Format(in TypedValue value)
    {
        if (value.IsNull) return "\\N";
        var inv = CultureInfo.InvariantCulture;
        return value.Type switch
        {
            DataType.String or DataType.Json => Escape(value.AsString),
            DataType.Int32 or DataType.Enum => value.AsInt32.ToString(inv),
            DataType.Int64 => value.AsInt64.ToString(inv),
            DataType.Decimal => value.AsDecimal.ToString(inv),
            DataType.Double => value.AsDouble.ToString("R", inv),
            DataType.Boolean => value.AsBoolean ? "true" : "false",
            DataType.Guid => value.AsGuid.ToString("D"),
            DataType.DateTime => value.AsDateTime.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.fff", inv),
            DataType.Date => value.AsDate.ToString("yyyy-MM-dd", inv),
            _ => throw new ArgumentOutOfRangeException(nameof(value)),
        };
    }

    private static string Escape(string s)
    {
        if (s.AsSpan().IndexOfAny("\\\t\n\r\0") < 0) return s;
        var sb = new StringBuilder(s.Length + 8);
        foreach (var c in s)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '\t': sb.Append("\\t"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\0': sb.Append("\\0"); break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// Reads the current JSON token of a result cell (JSONCompactEachRow with unquoted 64-bit integers and decimals,
    /// ISO date-times) as <paramref name="type"/>. UInt64 counts and Float64 averages convert per the declared column type.
    /// </summary>
    public static TypedValue Read(ref Utf8JsonReader reader, DataType type)
    {
        if (reader.TokenType == JsonTokenType.Null) return TypedValue.Null(type);
        var token = reader.TokenType;
        switch (type)
        {
            case DataType.String: return TypedValue.String(reader.GetString()!);
            case DataType.Json: return TypedValue.Json(reader.GetString()!);
            case DataType.Int32: return TypedValue.Int32(token == JsonTokenType.String ? int.Parse(reader.GetString()!, CultureInfo.InvariantCulture) : reader.GetInt32());
            case DataType.Enum: return TypedValue.Enum(reader.GetInt32());
            case DataType.Int64:
                if (token == JsonTokenType.String) return TypedValue.Int64(long.Parse(reader.GetString()!, CultureInfo.InvariantCulture));
                if (reader.TryGetInt64(out var l)) return TypedValue.Int64(l);
                return TypedValue.Int64(checked((long)reader.GetUInt64()));
            case DataType.Decimal:
                return TypedValue.Decimal(token == JsonTokenType.String
                    ? decimal.Parse(reader.GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture)
                    : reader.GetDecimal());
            case DataType.Double:
                if (token == JsonTokenType.String)
                    return TypedValue.Double(double.Parse(reader.GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture));
                return TypedValue.Double(reader.GetDouble());
            case DataType.Boolean:
                return TypedValue.Boolean(token == JsonTokenType.Number ? reader.GetInt32() != 0 : reader.GetBoolean());
            case DataType.Guid: return TypedValue.Guid(reader.GetGuid());
            case DataType.DateTime: return TypedValue.DateTime(ParseDateTime(reader.ValueSpan));
            case DataType.Date:
                return TypedValue.Date(DateOnly.ParseExact(reader.GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture));
            default:
                throw new ArgumentOutOfRangeException(nameof(type));
        }
    }

    /// <summary>ISO output ("2026-12-04T10:30:00.123Z"); also accepts "2026-12-04 10:30:00.123" (treated as UTC).</summary>
    private static DateTimeOffset ParseDateTime(ReadOnlySpan<byte> utf8)
    {
        Span<char> chars = stackalloc char[utf8.Length];
        var n = Encoding.UTF8.GetChars(utf8, chars);
        return DateTimeOffset.Parse(chars[..n], CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
    }
}
