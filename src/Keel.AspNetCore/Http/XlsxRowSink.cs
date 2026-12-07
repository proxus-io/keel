using Keel.Metadata;
using Keel.Runtime.Export;
using Keel.Runtime.Query;
using SpreadCheetah;
using SpreadCheetah.Styling;
using SpreadCheetah.Worksheets;

namespace Keel.AspNetCore.Http;

/// <summary>
/// XLSX through SpreadCheetah (cell API only): bold frozen header row with an auto filter, numbers and booleans as typed cells, dates
/// and timestamps (in the export time zone, with seconds; the zone is named in each timestamp column's header) as date cells, everything else — including guarded text — as typed string cells (never
/// formulas, so nothing can be evaluated). One sheet. Swapping the library means replacing this file (<see cref="IRowSink"/>).
/// </summary>
public sealed class XlsxRowSink(Stream output, TimeZoneInfo zone, string sheetName) : IRowSink
{
    private Spreadsheet? _sheet;
    private IReadOnlyList<ExportColumn> _columns = [];
    private Cell[] _cells = [];
    private StyleId? _date, _dateTime;

    public async ValueTask StartAsync(IReadOnlyList<ExportColumn> columns, CancellationToken cancellationToken)
    {
        _columns = columns;
        _cells = new Cell[columns.Count];
        _sheet = await Spreadsheet.CreateNewAsync(output, cancellationToken: cancellationToken);
        var options = new WorksheetOptions { FrozenRows = 1 };
        if (columns.Count > 0) options.AutoFilter = new AutoFilterOptions("A1:" + ColumnName(columns.Count) + "1");
        await _sheet.StartWorksheetAsync(SheetName(sheetName), options, cancellationToken);
        var bold = _sheet.AddStyle(new Style { Font = { Bold = true } });
        _date = _sheet.AddStyle(new Style { Format = NumberFormat.Custom("yyyy-mm-dd") });
        _dateTime = _sheet.AddStyle(new Style { Format = NumberFormat.Custom("yyyy-mm-dd hh:mm:ss") });
        var header = new Cell[columns.Count];
        for (var i = 0; i < columns.Count; i++)
            header[i] = new Cell(columns[i].DataType == DataType.DateTime ? HeaderWithZone(columns[i].Caption, zone) : columns[i].Caption, bold);
        await _sheet.AddRowAsync(header, cancellationToken);
    }

    public async ValueTask WriteRowAsync(TypedValue[] row, CancellationToken cancellationToken)
    {
        for (var i = 0; i < _columns.Count; i++) _cells[i] = ToCell(row[i], _columns[i].Member);
        await _sheet!.AddRowAsync(_cells, cancellationToken);
    }

    private Cell ToCell(in TypedValue v, MemberDescriptor? member)
    {
        if (v.IsNull) return new Cell();
        return v.Type switch
        {
            DataType.Int32 => new Cell(v.AsInt32),
            DataType.Int64 => new Cell(v.AsInt64),
            DataType.Decimal => new Cell(v.AsDecimal),
            DataType.Double => double.IsFinite(v.AsDouble) ? new Cell(v.AsDouble) : new Cell(),
            DataType.Boolean => new Cell(v.AsBoolean),
            DataType.Date => new Cell(v.AsDate.ToDateTime(TimeOnly.MinValue), _date),
            DataType.DateTime => new Cell(DateTime.SpecifyKind(TimeZoneInfo.ConvertTime(v.AsDateTime, zone).DateTime, DateTimeKind.Unspecified), _dateTime),
            DataType.Enum => new Cell(ExportValues.EnumCaption(member, v.AsInt32)),
            DataType.Guid => new Cell(v.AsGuid.ToString("D")),
            _ => new Cell(v.AsString),
        };
    }

    public async ValueTask CompleteAsync(CancellationToken cancellationToken)
    {
        if (_sheet is not null) await _sheet.FinishAsync(cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        if (_sheet is not null) await _sheet.DisposeAsync();
    }

    /// <summary>The caption of a timestamp column with its zone, e.g. <c>Created at (Europe/Berlin)</c>.</summary>
    public static string HeaderWithZone(string caption, TimeZoneInfo zone) => caption + " (" + Keel.Runtime.Time.KeelTimeZones.IdOf(zone) + ")";

    /// <summary>Excel sheet names: ≤ 31 characters, none of <c>[]:*?/\</c>.</summary>
    private static string SheetName(string caption)
    {
        var name = new string([.. caption.Where(c => c is not ('[' or ']' or ':' or '*' or '?' or '/' or '\\'))]).Trim();
        return name.Length == 0 ? "Export" : name.Length > 31 ? name[..31] : name;
    }

    private static string ColumnName(int n)
    {
        var name = "";
        while (n > 0)
        {
            var r = (n - 1) % 26;
            name = (char)('A' + r) + name;
            n = (n - 1) / 26;
        }
        return name;
    }
}
