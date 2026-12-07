using System.Globalization;
using Keel.Metadata;
using Keel.Runtime.Query;

namespace Keel.Runtime.Export;

/// <summary>One exported column: its caption (server-side), data type and member (enum captions).</summary>
public sealed record ExportColumn(string Caption, DataType DataType, MemberDescriptor? Member);

/// <summary>
/// Culture-invariant value rendering of exports (no culture but <see cref="CultureInfo.InvariantCulture"/>: hosts run with invariant
/// globalization) and the formula-injection guard.
/// </summary>
public static class ExportValues
{
    /// <summary>
    /// Text a spreadsheet could evaluate as a formula or command: first character <c>= + - @</c>, TAB, CR, or their full-width forms
    /// <c>＝ ＋ － ＠</c>. Such strings are prefixed with <c>'</c> in CSV; XLSX writes them as typed string cells (never formulas).
    /// </summary>
    public static bool NeedsGuard(string? text) =>
        text is { Length: > 0 } && text[0] is '=' or '+' or '-' or '@' or '\t' or '\r' or '＝' or '＋' or '－' or '＠';

    public static string Guard(string text) => NeedsGuard(text) ? "'" + text : text;

    /// <summary>Invariant decimal without trailing zeros (<c>1234.5000</c> → <c>1234.5</c>).</summary>
    public static string Decimal(decimal d) => d.ToString("0.############################", CultureInfo.InvariantCulture);

    /// <summary>The caption of an enum value (the number when unknown).</summary>
    public static string EnumCaption(MemberDescriptor? member, int value)
    {
        if (member is not null)
            foreach (var v in member.EnumValues)
                if (v.Value == value) return v.Caption;
        return value.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>A timestamp in <paramref name="zone"/>: ISO 8601 with <c>Z</c> for UTC, else the zone's offset.</summary>
    public static string DateTime(DateTimeOffset value, TimeZoneInfo zone)
    {
        if (zone == TimeZoneInfo.Utc) return value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", CultureInfo.InvariantCulture);
        return TimeZoneInfo.ConvertTime(value, zone).ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture);
    }

    /// <summary>The CSV text of a value before quoting (strings guarded; numbers never: <c>-5</c> stays a number). With
    /// <paramref name="decimalComma"/> decimals and doubles use <c>,</c> as the decimal separator (no grouping).</summary>
    public static string Text(in TypedValue value, MemberDescriptor? member, TimeZoneInfo zone, bool decimalComma = false)
    {
        if (decimalComma && !value.IsNull && value.Type is DataType.Decimal or DataType.Double)
            return Text(value, member, zone).Replace('.', ',');
        if (value.IsNull) return "";
        return value.Type switch
        {
            DataType.String => Guard(value.AsString),
            DataType.Json => Guard(value.AsString),
            DataType.Int32 => value.AsInt32.ToString(CultureInfo.InvariantCulture),
            DataType.Int64 => value.AsInt64.ToString(CultureInfo.InvariantCulture),
            DataType.Decimal => Decimal(value.AsDecimal),
            DataType.Double => value.AsDouble.ToString("R", CultureInfo.InvariantCulture),
            DataType.Boolean => value.AsBoolean ? "true" : "false",
            DataType.Enum => Guard(EnumCaption(member, value.AsInt32)),
            DataType.Guid => value.AsGuid.ToString("D"),
            DataType.Date => value.AsDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            DataType.DateTime => DateTime(value.AsDateTime, zone),
            _ => value.ToString(),
        };
    }

    /// <summary>RFC 4180 field: quoted when it contains the delimiter, a quote, CR or LF, or leading/trailing spaces (quotes doubled).</summary>
    public static string Quote(string text, char delimiter)
    {
        var quote = text.Length > 0 && (text[0] == ' ' || text[^1] == ' ');
        if (!quote)
            foreach (var c in text)
                if (c == delimiter || c is '"' or '\r' or '\n') { quote = true; break; }
        return quote ? "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : text;
    }

    /// <summary>An IANA (or Windows, via the embedded CLDR table) time zone id; null when unknown. Null/empty ⇒ UTC.</summary>
    public static TimeZoneInfo? FindZone(string? id) => Time.KeelTimeZones.Find(id);
}

/// <summary>Writes export rows to a destination (CSV / XLSX). Asynchronous only (Kestrel forbids synchronous IO).</summary>
public interface IRowSink : IAsyncDisposable
{
    ValueTask StartAsync(IReadOnlyList<ExportColumn> columns, CancellationToken cancellationToken);
    ValueTask WriteRowAsync(TypedValue[] row, CancellationToken cancellationToken);
    ValueTask CompleteAsync(CancellationToken cancellationToken);
}

/// <summary>
/// CSV (RFC 4180): UTF-8 with BOM (Excel shows non-ASCII text correctly), CRLF, the chosen delimiter and decimal separator (a decimal
/// comma is quoted when the delimiter is a comma), guarded and quoted fields;
/// buffered and flushed to the stream every 64 KB with asynchronous writes.
/// </summary>
public sealed class CsvRowSink(Stream output, TimeZoneInfo zone, char delimiter = ',', bool decimalComma = false) : IRowSink
{
    private const int FlushBytes = 64 * 1024;
    private static readonly System.Text.UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
    private readonly System.Text.StringBuilder _line = new(256);
    private readonly MemoryStream _buffer = new(FlushBytes + 4096);
    private IReadOnlyList<ExportColumn> _columns = [];

    public async ValueTask StartAsync(IReadOnlyList<ExportColumn> columns, CancellationToken cancellationToken)
    {
        _columns = columns;
        _buffer.Write([0xEF, 0xBB, 0xBF]);
        _line.Clear();
        for (var i = 0; i < columns.Count; i++)
        {
            if (i > 0) _line.Append(delimiter);
            _line.Append(ExportValues.Quote(ExportValues.Guard(columns[i].Caption), delimiter));
        }
        await EndLineAsync(cancellationToken);
    }

    public async ValueTask WriteRowAsync(TypedValue[] row, CancellationToken cancellationToken)
    {
        _line.Clear();
        for (var i = 0; i < _columns.Count; i++)
        {
            if (i > 0) _line.Append(delimiter);
            _line.Append(ExportValues.Quote(ExportValues.Text(row[i], _columns[i].Member, zone, decimalComma), delimiter));
        }
        await EndLineAsync(cancellationToken);
    }

    public async ValueTask CompleteAsync(CancellationToken cancellationToken)
    {
        await FlushAsync(cancellationToken);
        await output.FlushAsync(cancellationToken);
    }

    private async ValueTask EndLineAsync(CancellationToken cancellationToken)
    {
        _line.Append("\r\n");
        var bytes = Utf8.GetBytes(_line.ToString());
        _buffer.Write(bytes);
        if (_buffer.Length >= FlushBytes) await FlushAsync(cancellationToken);
    }

    private async ValueTask FlushAsync(CancellationToken cancellationToken)
    {
        if (_buffer.Length == 0) return;
        await output.WriteAsync(_buffer.GetBuffer().AsMemory(0, (int)_buffer.Length), cancellationToken);
        _buffer.SetLength(0);
    }

    public ValueTask DisposeAsync()
    {
        _buffer.Dispose();
        return ValueTask.CompletedTask;
    }
}
