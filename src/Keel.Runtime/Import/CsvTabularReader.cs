using System.Globalization;
using System.Text;
using Keel.Runtime.I18n;

namespace Keel.Runtime.Import;

/// <summary>
/// RFC 4180 CSV over a decoder: quoted fields, <c>""</c> escapes, CR / LF / CRLF and newlines inside quotes. Limits are enforced while
/// tokenizing (field length ≤ <see cref="ImportLimits.MaxCellChars"/>, columns ≤ <see cref="ImportLimits.MaxColumns"/>). An unterminated
/// quote is 400 <c>import.malformed</c> with the record's line; invalid UTF-8 (strict mode) too. Mostly-NUL content is not text (400
/// <c>import.unsupportedFormat</c>); single NULs and unpaired surrogates pass through and become cell errors later. Lenient where Excel
/// is: a quote inside an unquoted field and text after a closing quote are kept literally.
/// </summary>
internal sealed class CsvTabularReader : ITabularReader
{
    private readonly StreamReader _reader;
    private readonly char _delimiter;
    private readonly ImportLimits _limits;
    private readonly char[] _buffer = new char[8192];
    private int _length, _position;
    private bool _eof;
    private int _record, _line = 1;
    private readonly StringBuilder _field = new();
    private readonly List<string> _fields = [];

    private CsvTabularReader(StreamReader reader, char delimiter, string encoding, string name, ImportLimits limits)
    {
        _reader = reader;
        _delimiter = delimiter;
        _limits = limits;
        Encoding = encoding;
        Sheets = [name];
    }

    public IReadOnlyList<string> Sheets { get; }
    public bool Date1904 => false;
    public char? Delimiter => _delimiter;
    public string? Encoding { get; }

    public static async ValueTask<CsvTabularReader> OpenAsync(Stream stream, TabularOptions options, ImportLimits limits,
        CancellationToken cancellationToken)
    {
        var head = new byte[4];
        stream.Position = 0;
        var n = await ImportFormat.ReadAtLeastAsync(stream, head, 4, cancellationToken);
        var (bomLength, bomEncoding) = ImportFormat.Bom(head.AsSpan(0, n));
        var name = bomEncoding ?? options.Encoding ?? ImportFormat.Utf8;
        if (bomEncoding is null && options.Encoding is null)
        {
            stream.Position = 0;
            name = await ImportFormat.DetectEncodingAsync(stream, options.Locale ?? "en", cancellationToken);
        }
        var encoding = ImportFormat.GetEncoding(name) ?? throw KeelImportException.Bad(ImportMessageCodes.UnsupportedFormat);
        stream.Position = bomLength;
        var reader = new StreamReader(stream, encoding, detectEncodingFromByteOrderMarks: false, 64 * 1024, leaveOpen: false);
        var delimiter = options.Delimiter ?? '\0';
        try
        {
            var probe = new char[64 * 1024];
            var read = await ReadBlockAsync(reader, probe, cancellationToken);
            var nuls = probe.AsSpan(0, read).Count('\0');
            if (nuls > 16 && nuls * 20 > read) throw KeelImportException.Bad(ImportMessageCodes.UnsupportedFormat);
            if (delimiter == '\0') delimiter = ImportFormat.DetectDelimiter(probe.AsSpan(0, read));
        }
        catch (DecoderFallbackException)
        {
            reader.Dispose();
            throw KeelImportException.Bad(ImportMessageCodes.Malformed, ("line", "1"));
        }
        stream.Position = bomLength;
        reader.DiscardBufferedData();
        return new CsvTabularReader(reader, delimiter, name, "CSV", limits);
    }

    public async ValueTask<TabularRow?> ReadAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            var fields = await ReadRecordAsync(cancellationToken);
            if (fields is null) return null;
            _record++;
            if (fields.TrueForAll(f => f.Length == 0)) continue;
            var cells = new TabularCell[fields.Count];
            for (var i = 0; i < cells.Length; i++) cells[i] = TabularCell.OfText(fields[i]);
            return new TabularRow(_record, cells);
        }
    }

    /// <summary>The fields of the next record, or null at the end of the input.</summary>
    private async ValueTask<List<string>?> ReadRecordAsync(CancellationToken cancellationToken)
    {
        _fields.Clear();
        _field.Clear();
        var quoted = false;
        var startLine = _line;
        var any = false;
        try
        {
            while (true)
            {
                if (_position >= _length && !await FillAsync(cancellationToken))
                {
                    if (quoted) throw KeelImportException.Bad(ImportMessageCodes.Malformed, ("line", startLine.ToString(CultureInfo.InvariantCulture)));
                    if (!any) return null;
                    EndField();
                    return _fields;
                }
                var c = _buffer[_position++];
                any = true;
                if (quoted)
                {
                    if (c == '"')
                    {
                        if (_position >= _length) await FillAsync(cancellationToken);
                        if (_position < _length && _buffer[_position] == '"') { _position++; Append('"'); }
                        else quoted = false;
                        continue;
                    }
                    if (c == '\n') _line++;
                    Append(c);
                    continue;
                }
                if (c == _delimiter) { EndField(); continue; }
                if (c == '"' && _field.Length == 0) { quoted = true; continue; }
                if (c is '\r' or '\n')
                {
                    if (c == '\r')
                    {
                        if (_position >= _length) await FillAsync(cancellationToken);
                        if (_position < _length && _buffer[_position] == '\n') _position++;
                    }
                    _line++;
                    EndField();
                    return _fields;
                }
                Append(c);
            }
        }
        catch (DecoderFallbackException)
        {
            throw KeelImportException.Bad(ImportMessageCodes.Malformed, ("line", _line.ToString(CultureInfo.InvariantCulture)));
        }
    }

    private void Append(char c)
    {
        if (_field.Length >= _limits.MaxCellChars) throw KeelImportException.Bad(ImportMessageCodes.LimitExceeded, ("limit", "cellChars"));
        _field.Append(c);
    }

    private void EndField()
    {
        if (_fields.Count >= _limits.MaxColumns)
        {
            if (_field.Length == 0) { _field.Clear(); return; } // trailing empty columns beyond the limit are harmless
            throw new KeelImportException(400, ImportMessageCodes.TooManyColumns,
                [new MessageArg("max", _limits.MaxColumns.ToString(CultureInfo.InvariantCulture))]);
        }
        _fields.Add(_field.ToString());
        _field.Clear();
    }

    private async ValueTask<bool> FillAsync(CancellationToken cancellationToken)
    {
        if (_eof) return false;
        _length = await _reader.ReadAsync(_buffer.AsMemory(), cancellationToken);
        _position = 0;
        if (_length == 0) _eof = true;
        return _length > 0;
    }

    private static async ValueTask<int> ReadBlockAsync(StreamReader reader, char[] buffer, CancellationToken cancellationToken)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var n = await reader.ReadAsync(buffer.AsMemory(total), cancellationToken);
            if (n == 0) break;
            total += n;
        }
        return total;
    }

    public ValueTask DisposeAsync()
    {
        _reader.Dispose();
        return ValueTask.CompletedTask;
    }
}
