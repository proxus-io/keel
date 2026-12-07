namespace Keel.Runtime.I18n;

/// <summary>
/// Message codes of CSV/XLSX import (problem <c>"code"</c>, per-cell error codes of the import report) with their English and Turkish
/// templates. <see cref="MessageCodes.Template"/> and <see cref="BuiltInTranslations.All"/> include them.
/// </summary>
public static class ImportMessageCodes
{
    public const string Forbidden = "keel.forbidden.import";
    public const string TooLarge = "import.tooLarge";
    public const string UnsupportedFormat = "import.unsupportedFormat";
    public const string Malformed = "import.malformed";
    public const string LimitExceeded = "import.limitExceeded";
    public const string TooManyRows = "import.tooManyRows";
    public const string TooManyColumns = "import.tooManyColumns";
    public const string Empty = "import.empty";
    public const string BadMapping = "import.badMapping";
    public const string PreviewRequired = "import.previewRequired";
    public const string PreviewStale = "import.previewStale";
    public const string AlreadyCommitted = "import.alreadyCommitted";
    public const string Busy = "import.busy";
    public const string HasErrors = "import.hasErrors";
    public const string TooManyRowsAtomic = "import.tooManyRowsAtomic";
    public const string TooManyPreviews = "import.tooManyPreviews";
    public const string TooManyPending = "import.tooManyPending";
    public const string Concurrent = "import.concurrent";
    public const string ParseNumber = "import.parse.number";
    public const string ParseInteger = "import.parse.integer";
    public const string ParseDate = "import.parse.date";
    public const string ParseDateTime = "import.parse.dateTime";
    public const string ParseBoolean = "import.parse.boolean";
    public const string ParseEnum = "import.parse.enum";
    public const string ParseGuid = "import.parse.guid";
    public const string ReferenceNotFound = "import.reference.notFound";
    public const string ReferenceAmbiguous = "import.reference.ambiguous";
    public const string DuplicateKey = "import.duplicateKey";
    public const string DuplicateUnique = "import.duplicateUnique";
    public const string NotFound = "import.notFound";
    public const string NotWritable = "import.notWritable";
    public const string ChangedSincePreview = "import.changedSincePreview";
    public const string FormulaNoValue = "import.formulaNoValue";
    public const string FormulaValue = "import.formulaValue";
    public const string CellError = "import.cellError";
    public const string UnmappedRequired = "import.unmappedRequired";
    public const string ColumnIgnored = "import.columnIgnored";
    public const string ColumnDuplicate = "import.columnDuplicate";
    public const string AmbiguousNumbers = "import.ambiguousNumbers";
    public const string DateFraction = "import.dateFraction";
    public const string ErrorsColumn = "import.errorsColumn";

    /// <summary>English templates.</summary>
    public static IReadOnlyDictionary<string, string> English { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Forbidden] = "Importing '{entity}' is not allowed.",
        [TooLarge] = "The file exceeds {max} bytes.",
        [UnsupportedFormat] = "Upload a CSV or .xlsx file (save older Excel files as .xlsx).",
        [Malformed] = "The file cannot be read (line {line}).",
        [LimitExceeded] = "The file exceeds the import limits ({limit}).",
        [TooManyRows] = "The file has more than {max} rows.",
        [TooManyColumns] = "The file has more than {max} columns.",
        [Empty] = "The file has no data rows.",
        [BadMapping] = "Check the column mapping.",
        [PreviewRequired] = "Preview the import before importing.",
        [PreviewStale] = "The data or mapping changed since the preview. Run the preview again.",
        [AlreadyCommitted] = "This file was already imported.",
        [Busy] = "Another import is running. Try again in a moment.",
        [HasErrors] = "All or nothing needs a preview without errors.",
        [TooManyRowsAtomic] = "All or nothing is limited to {max} rows.",
        [TooManyPreviews] = "This file was previewed too often; upload it again.",
        [TooManyPending] = "You have too many open imports; finish or discard one first.",
        [Concurrent] = "Another import is running. Try again in a moment.",
        [ParseNumber] = "'{value}' is not a number.",
        [ParseInteger] = "'{value}' is not a whole number.",
        [ParseDate] = "'{value}' is not a date ({format}).",
        [ParseDateTime] = "'{value}' is not a date and time.",
        [ParseBoolean] = "'{value}' is not yes or no.",
        [ParseEnum] = "'{value}' is not one of: {values}.",
        [ParseGuid] = "'{value}' is not an id.",
        [ReferenceNotFound] = "No {entity} matches '{value}'.",
        [ReferenceAmbiguous] = "'{value}' matches several {entity} records; match by {alternative}.",
        [DuplicateKey] = "{member} '{value}' also appears in row {row}.",
        [DuplicateUnique] = "Same {members} as row {row}.",
        [NotFound] = "No record with this {member} that you may change.",
        [NotWritable] = "This record exists but you may not change it.",
        [ChangedSincePreview] = "The record was changed after the preview.",
        [FormulaNoValue] = "The formula has no calculated value; save the file in Excel first.",
        [FormulaValue] = "Formula results were imported as values.",
        [CellError] = "The cell contains an error ({value}).",
        [UnmappedRequired] = "Required field '{member}' is not mapped.",
        [ColumnIgnored] = "Column '{column}' is not imported.",
        [ColumnDuplicate] = "Column '{column}' maps to a field that an earlier column already uses.",
        [AmbiguousNumbers] = "Numbers like '1.234' can be read two ways; check the preview.",
        [DateFraction] = "The time part of a date was ignored.",
        [ErrorsColumn] = "Errors",
    };

    /// <summary>Turkish templates.</summary>
    public static IReadOnlyDictionary<string, string> Turkish { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Forbidden] = "'{entity}' içe aktarma izniniz yok.",
        [TooLarge] = "Dosya {max} bayt sınırını aşıyor.",
        [UnsupportedFormat] = "CSV veya .xlsx dosyası yükleyin (eski Excel dosyalarını .xlsx olarak kaydedin).",
        [Malformed] = "Dosya okunamıyor (satır {line}).",
        [LimitExceeded] = "Dosya içe aktarma sınırlarını aşıyor ({limit}).",
        [TooManyRows] = "Dosyada {max} satırdan fazla var.",
        [TooManyColumns] = "Dosyada {max} sütundan fazla var.",
        [Empty] = "Dosyada veri satırı yok.",
        [BadMapping] = "Sütun eşleştirmesini kontrol edin.",
        [PreviewRequired] = "İçe aktarmadan önce önizleme yapın.",
        [PreviewStale] = "Veri veya eşleştirme önizlemeden sonra değişti. Önizlemeyi yeniden çalıştırın.",
        [AlreadyCommitted] = "Bu dosya zaten içe aktarıldı.",
        [Busy] = "Başka bir içe aktarma çalışıyor. Birazdan tekrar deneyin.",
        [HasErrors] = "\"Ya hepsi ya hiçbiri\" için hatasız bir önizleme gerekir.",
        [TooManyRowsAtomic] = "\"Ya hepsi ya hiçbiri\" en fazla {max} satırla sınırlıdır.",
        [TooManyPreviews] = "Bu dosya çok sık önizlendi; dosyayı yeniden yükleyin.",
        [TooManyPending] = "Açık içe aktarmanız çok fazla; önce birini tamamlayın veya vazgeçin.",
        [Concurrent] = "Başka bir içe aktarma çalışıyor. Birazdan tekrar deneyin.",
        [ParseNumber] = "'{value}' bir sayı değil.",
        [ParseInteger] = "'{value}' bir tam sayı değil.",
        [ParseDate] = "'{value}' geçerli bir tarih değil ({format}).",
        [ParseDateTime] = "'{value}' geçerli bir tarih-saat değil.",
        [ParseBoolean] = "'{value}' evet ya da hayır değil.",
        [ParseEnum] = "'{value}' şunlardan biri değil: {values}.",
        [ParseGuid] = "'{value}' bir kimlik değil.",
        [ReferenceNotFound] = "'{value}' ile eşleşen {entity} yok.",
        [ReferenceAmbiguous] = "'{value}' birden fazla {entity} kaydıyla eşleşiyor; {alternative} ile eşleştirin.",
        [DuplicateKey] = "{member} '{value}' {row}. satırda da var.",
        [DuplicateUnique] = "{row}. satırla aynı {members}.",
        [NotFound] = "Bu {member} ile değiştirebileceğiniz bir kayıt yok.",
        [NotWritable] = "Bu kayıt mevcut ancak değiştirme izniniz yok.",
        [ChangedSincePreview] = "Kayıt önizlemeden sonra değiştirildi.",
        [FormulaNoValue] = "Formülün hesaplanmış değeri yok; dosyayı önce Excel'de kaydedin.",
        [FormulaValue] = "Formül sonuçları değer olarak aktarıldı.",
        [CellError] = "Hücre bir hata içeriyor ({value}).",
        [UnmappedRequired] = "Zorunlu alan '{member}' eşleştirilmedi.",
        [ColumnIgnored] = "'{column}' sütunu içe aktarılmıyor.",
        [ColumnDuplicate] = "'{column}' sütunu, önceki bir sütunun kullandığı alana eşleşiyor.",
        [AmbiguousNumbers] = "'1.234' gibi sayılar iki şekilde okunabilir; önizlemeyi kontrol edin.",
        [DateFraction] = "Tarihin saat kısmı yok sayıldı.",
        [ErrorsColumn] = "Hatalar",
    };
}
