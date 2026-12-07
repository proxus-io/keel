namespace Keel.Runtime.Import;

/// <summary>Import file formats.</summary>
public enum ImportFileFormat : byte { Csv = 1, Xlsx = 2 }

/// <summary>What a cell holds (XLSX types; CSV cells are text or empty).</summary>
public enum CellKind : byte { Empty, Text, Number, Boolean, Error }

/// <summary>
/// One cell: <see cref="Text"/> for Text / Error, <see cref="Number"/> for Number (and 1/0 for Boolean). <see cref="Formula"/>: the cell
/// had a formula and this is its cached value (formulas are never evaluated).
/// </summary>
public readonly record struct TabularCell(CellKind Kind, string? Text, double Number, bool Formula = false)
{
    public static readonly TabularCell Empty = new(CellKind.Empty, null, 0);
    public static TabularCell OfText(string text) => text.Length == 0 ? Empty : new(CellKind.Text, text, 0);
    public bool IsEmpty => Kind == CellKind.Empty;

    /// <summary>The cell as the user sees it (numbers in invariant shortest form, booleans TRUE / FALSE).</summary>
    public string Display => Kind switch
    {
        CellKind.Text or CellKind.Error => Text ?? "",
        CellKind.Number => Number.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
        CellKind.Boolean => Number != 0 ? "TRUE" : "FALSE",
        _ => "",
    };
}

/// <summary>A row of the file; <see cref="Number"/> is the 1-based row number in the file (what Excel shows, or the CSV record number).</summary>
public sealed record TabularRow(int Number, TabularCell[] Cells)
{
    public TabularCell this[int column] => column < Cells.Length ? Cells[column] : TabularCell.Empty;
}

/// <summary>A forward-only reader of one sheet (CSV: the whole file). Fully empty rows are skipped (their numbers are kept).</summary>
public interface ITabularReader : IAsyncDisposable
{
    /// <summary>Visible sheet names (CSV: one entry).</summary>
    IReadOnlyList<string> Sheets { get; }

    /// <summary>XLSX <c>workbookPr/@date1904</c>.</summary>
    bool Date1904 { get; }

    /// <summary>CSV: the delimiter in use (given or detected); null for XLSX.</summary>
    char? Delimiter => null;

    /// <summary>CSV: the encoding in use (given, BOM or detected); null for XLSX.</summary>
    string? Encoding => null;

    /// <summary>The next non-empty row (the header row included), or null at the end.</summary>
    ValueTask<TabularRow?> ReadAsync(CancellationToken cancellationToken);
}

/// <summary>How to read a file: the sheet (XLSX), the 1-based header row, the CSV delimiter and encoding (null = detected; legacy code
/// page by <see cref="Locale"/>).</summary>
public sealed record TabularOptions(int Sheet = 0, int HeaderRow = 1, char? Delimiter = null, string? Encoding = null, string? Locale = null);

/// <summary>Opens readers over a seekable stream (the reader owns the stream).</summary>
public static class TabularReaders
{
    public static async ValueTask<ITabularReader> OpenAsync(Stream seekable, ImportFileFormat format, TabularOptions options, ImportLimits limits,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(seekable);
        if (!seekable.CanSeek) throw new ArgumentException("The import stream must be seekable.", nameof(seekable));
        return format == ImportFileFormat.Xlsx
            ? await XlsxSheetReader.OpenAsync(seekable, options.Sheet, limits, cancellationToken)
            : await CsvTabularReader.OpenAsync(seekable, options, limits, cancellationToken);
    }
}
