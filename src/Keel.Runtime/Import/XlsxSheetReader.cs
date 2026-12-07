using System.Globalization;
using System.Text;
using System.Xml;
using Keel.Runtime.I18n;

namespace Keel.Runtime.Import;

/// <summary>
/// Streams the <c>sheetData</c> of one worksheet (<see cref="XlsxPackage"/> applies the archive and XML guards):
/// <c>&lt;row r&gt;</c> / <c>&lt;c r t&gt;</c> with <c>&lt;v&gt;</c>, <c>&lt;is&gt;&lt;t&gt;</c> and <c>&lt;f&gt;</c>. Cell types: <c>s</c> shared
/// string (index out of range ⇒ malformed), <c>inlineStr</c> / <c>str</c> text, <c>b</c> boolean, <c>e</c> error (<c>#N/A</c>), <c>d</c>
/// ISO text, otherwise a number. A column beyond <see cref="ImportLimits.MaxColumns"/> is 400 <c>import.tooManyColumns</c>; a missing
/// <c>r</c> means "next". Styles are not read (the target member's type decides whether a number is a date serial). Formulas are never
/// evaluated: a formula cell yields its cached value with <see cref="TabularCell.Formula"/> set; without a cached value it is an error
/// cell with no text (<c>import.formulaNoValue</c>). Merged cells hold their value in the top-left cell only.
/// </summary>
internal sealed class XlsxSheetReader : ITabularReader
{
    private readonly XlsxPackage _package;
    private readonly XmlReader _sheet;
    private readonly List<string> _shared;
    private readonly ImportLimits _limits;
    private int _lastRow;
    private bool _inData, _done;

    private XlsxSheetReader(XlsxPackage package, XmlReader sheet, List<string> shared, ImportLimits limits)
    {
        _package = package;
        _sheet = sheet;
        _shared = shared;
        _limits = limits;
        Sheets = [.. package.Sheets.Select(s => s.Name)];
    }

    public IReadOnlyList<string> Sheets { get; }
    public bool Date1904 => _package.Date1904;

    public static async ValueTask<ITabularReader> OpenAsync(Stream seekable, int sheet, ImportLimits limits, CancellationToken cancellationToken)
    {
        // The package reads synchronously from a seekable local stream (temp file or memory); a remote blob is copied first.
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        var package = XlsxPackage.Open(seekable, limits);
        try
        {
            if (sheet < 0 || sheet >= package.Sheets.Count) throw KeelImportException.Bad(ImportMessageCodes.Malformed, ("line", "0"));
            var shared = package.ReadSharedStrings();
            var reader = package.OpenXml(package.Sheets[sheet].Path) ?? throw XlsxPackage.Malformed();
            return new XlsxSheetReader(package, reader, shared, limits);
        }
        catch (Exception ex) when (ex is XmlException or InvalidDataException or FormatException or OverflowException)
        {
            package.Dispose();
            throw XlsxPackage.Malformed();
        }
        catch
        {
            package.Dispose();
            throw;
        }
    }

    public ValueTask<TabularRow?> ReadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            while (true)
            {
                var row = NextRow();
                if (row is null || row.Cells.Any(c => !c.IsEmpty)) return ValueTask.FromResult(row);
            }
        }
        catch (Exception ex) when (ex is XmlException or InvalidDataException or FormatException or OverflowException)
        {
            throw XlsxPackage.Malformed(_lastRow);
        }
    }

    private TabularRow? NextRow()
    {
        var r = _sheet;
        while (!_done && r.Read())
        {
            if (r.NodeType == XmlNodeType.EndElement && r.LocalName == "sheetData") { _done = true; break; }
            if (r.NodeType != XmlNodeType.Element) continue;
            if (r.LocalName == "sheetData") { _inData = true; continue; }
            if (!_inData || r.LocalName != "row") continue;
            var number = r.GetAttribute("r") is { } rr ? int.Parse(rr, NumberStyles.None, CultureInfo.InvariantCulture) : _lastRow + 1;
            if (number <= _lastRow || number > 1_048_576) throw XlsxPackage.Malformed(number);
            _lastRow = number;
            var cells = new List<TabularCell>();
            if (r.IsEmptyElement) return new TabularRow(number, []);
            var depth = r.Depth;
            while (r.Read() && !(r.NodeType == XmlNodeType.EndElement && r.Depth == depth))
            {
                if (r.NodeType != XmlNodeType.Element || r.LocalName != "c") continue;
                var column = r.GetAttribute("r") is { } cr ? Column(cr, number) : cells.Count;
                if (column >= _limits.MaxColumns)
                    throw new KeelImportException(400, ImportMessageCodes.TooManyColumns,
                        [new MessageArg("max", _limits.MaxColumns.ToString(CultureInfo.InvariantCulture))]);
                if (column < cells.Count) throw XlsxPackage.Malformed(number);
                while (cells.Count < column) cells.Add(TabularCell.Empty);
                cells.Add(Cell(r, number));
            }
            return new TabularRow(number, [.. cells]);
        }
        return null;
    }

    /// <summary>Parses one <c>&lt;c&gt;</c> (the reader ends on its end tag, or on the element itself when empty).</summary>
    private TabularCell Cell(XmlReader r, int row)
    {
        var type = r.GetAttribute("t");
        if (r.IsEmptyElement) return TabularCell.Empty;
        var depth = r.Depth;
        string? value = null, inline = null;
        var formula = false;
        var more = r.Read();
        while (more && !(r.NodeType == XmlNodeType.EndElement && r.Depth == depth))
        {
            if (r.NodeType == XmlNodeType.Element)
            {
                switch (r.LocalName)
                {
                    case "f":
                        formula = true;
                        r.Skip(); // never evaluated; Skip ends on the next node
                        continue;
                    case "v":
                        value = r.ReadElementContentAsString(); // ends after </v>
                        if (value.Length > _limits.MaxCellChars) throw KeelImportException.Bad(ImportMessageCodes.LimitExceeded, ("limit", "cellChars"));
                        continue;
                    case "is":
                        inline = Inline(r);
                        break;
                    default:
                        r.Skip();
                        continue;
                }
            }
            more = r.Read();
        }
        return Build(type, value, inline, formula, row);
    }

    /// <summary>The text of an <c>&lt;is&gt;</c> element (runs concatenated, phonetic runs ignored); the reader ends on <c>&lt;/is&gt;</c>.</summary>
    private string Inline(XmlReader r)
    {
        if (r.IsEmptyElement) return "";
        var depth = r.Depth;
        var text = new StringBuilder();
        var more = r.Read();
        while (more && !(r.NodeType == XmlNodeType.EndElement && r.Depth == depth))
        {
            if (r.NodeType == XmlNodeType.Element && r.LocalName == "rPh") { r.Skip(); continue; }
            if (r.NodeType == XmlNodeType.Element && r.LocalName == "t")
            {
                text.Append(r.ReadElementContentAsString());
                if (text.Length > _limits.MaxCellChars) throw KeelImportException.Bad(ImportMessageCodes.LimitExceeded, ("limit", "cellChars"));
                continue;
            }
            more = r.Read();
        }
        return XlsxPackage.Unescape(text.ToString());
    }

    private TabularCell Build(string? type, string? value, string? inline, bool formula, int row)
    {
        if (type == "inlineStr") return inline is { Length: > 0 } t ? new(CellKind.Text, t, 0, formula) : Empty(formula);
        if (value is null) return Empty(formula);
        switch (type)
        {
            case "s":
                if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var index) || index >= _shared.Count)
                    throw XlsxPackage.Malformed(row);
                return _shared[index].Length == 0 ? TabularCell.Empty : new(CellKind.Text, _shared[index], 0, formula);
            case "str":
            case "d":
                return value.Length == 0 ? Empty(formula) : new(CellKind.Text, XlsxPackage.Unescape(value), 0, formula);
            case "b":
                return new(CellKind.Boolean, null, value is "1" or "true" ? 1 : 0, formula);
            case "e":
                return new(CellKind.Error, value, 0, formula);
            default:
                if (value.Length == 0) return Empty(formula);
                return new(CellKind.Number, null, double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture), formula);
        }
    }

    /// <summary>A formula without a cached value is an error cell without text; an empty plain cell is empty.</summary>
    private static TabularCell Empty(bool formula) => formula ? new(CellKind.Error, null, 0, true) : TabularCell.Empty;

    /// <summary>Zero-based column of a cell reference (<c>B5</c> ⇒ 1); the row part must match the row.</summary>
    internal static int Column(string reference, int row)
    {
        var column = 0;
        var i = 0;
        for (; i < reference.Length && char.IsAsciiLetterUpper(reference[i]); i++)
        {
            column = column * 26 + (reference[i] - 'A' + 1);
            if (column > 16_384) throw XlsxPackage.Malformed(row);
        }
        if (i == 0 || i == reference.Length) throw XlsxPackage.Malformed(row);
        return column - 1;
    }

    public ValueTask DisposeAsync()
    {
        _sheet.Dispose();
        _package.Dispose();
        return ValueTask.CompletedTask;
    }
}
