using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using Keel.Runtime.I18n;

namespace Keel.Runtime.Import;

/// <summary>
/// A hardened, read-only view of an XLSX package (<see cref="ZipArchive"/> + <see cref="XmlReader"/>, no third-party parser):
/// <list type="bullet">
/// <item>Archive: at most <see cref="ImportLimits.MaxZipEntries"/> entries; only <c>[Content_Types].xml</c>, the workbook, its
/// relationships, the shared strings and the selected worksheet are ever opened. Per part: declared size ≤ MaxPartBytes and (above
/// 1 MiB) declared ratio ≤ MaxCompressionRatio; actual inflated bytes are counted by <see cref="LimitedReadStream"/> per part and
/// archive-wide (MaxUncompressedBytes), so lying headers do not help.</item>
/// <item>XML: DTDs prohibited (DOCTYPE ⇒ <c>import.malformed</c>: no XXE, no entity expansion), no resolver, comments and processing
/// instructions ignored, document size bounded. Elements match by local name (Transitional and Strict OOXML).</item>
/// <item>Relationships: targets must resolve inside <c>xl/</c> (no <c>..</c> escapes, no external targets); otherwise malformed.</item>
/// <item>Only <c>spreadsheetml.sheet.main+xml</c> workbooks are read: macro-enabled (.xlsm), binary (.xlsb) and template packages are
/// unsupported formats.</item>
/// </list>
/// Library choice (2026-12): SpreadCheetah writes only; ExcelDataReader / Sylvan / MiniExcel / ClosedXML / NPOI are not verified for
/// trimming and Native AOT, are reflection- or DOM-based, or bring the legacy .xls attack surface; EPPlus fails the license policy.
/// </summary>
internal sealed class XlsxPackage : IDisposable
{
    private const string MainContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml";
    private const long RatioCheckFrom = 1024 * 1024;
    private readonly ZipArchive _zip;
    private readonly ImportLimits _limits;
    private readonly InflatedBytes _inflated;

    private XlsxPackage(ZipArchive zip, ImportLimits limits)
    {
        _zip = zip;
        _limits = limits;
        _inflated = new InflatedBytes(limits.MaxUncompressedBytes);
    }

    /// <summary>Visible sheets: (name, part path).</summary>
    public List<(string Name, string Path)> Sheets { get; } = [];
    public bool Date1904 { get; private set; }
    public string? SharedStringsPath { get; private set; }

    public static XlsxPackage Open(Stream seekable, ImportLimits limits)
    {
        ZipArchive zip;
        try
        {
            zip = new ZipArchive(seekable, ZipArchiveMode.Read, leaveOpen: false);
        }
        catch (InvalidDataException)
        {
            throw Malformed();
        }
        var package = new XlsxPackage(zip, limits);
        try
        {
            if (zip.Entries.Count > limits.MaxZipEntries) throw KeelImportException.Bad(ImportMessageCodes.LimitExceeded, ("limit", "entries"));
            var workbook = package.MainPart();
            package.ReadWorkbook(workbook);
            return package;
        }
        catch (Exception ex) when (ex is XmlException or InvalidDataException or FormatException or OverflowException)
        {
            package.Dispose();
            throw Malformed();
        }
        catch
        {
            package.Dispose();
            throw;
        }
    }

    public static KeelImportException Malformed(int line = 0) =>
        KeelImportException.Bad(ImportMessageCodes.Malformed, ("line", line.ToString(CultureInfo.InvariantCulture)));

    /// <summary>
    /// The workbook part: the package's <c>officeDocument</c> relationship (else the content types' main part), whose content type
    /// (its Override, else the Default of its extension, as SpreadCheetah writes it) must be a plain .xlsx workbook — macro-enabled,
    /// template and binary workbooks are refused.
    /// </summary>
    private string MainPart()
    {
        var defaults = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? declared = null;
        using (var reader = OpenXml("[Content_Types].xml") ?? throw KeelImportException.Bad(ImportMessageCodes.UnsupportedFormat))
        {
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element) continue;
                var type = reader.GetAttribute("ContentType") ?? "";
                if (reader.LocalName == "Default") defaults[reader.GetAttribute("Extension") ?? ""] = type;
                else if (reader.LocalName == "Override" && reader.GetAttribute("PartName") is { Length: > 0 } part)
                {
                    overrides[part.TrimStart('/')] = type;
                    if (type.EndsWith(".main+xml", StringComparison.Ordinal) || type.Contains("sheet.binary", StringComparison.Ordinal)) declared = part;
                }
            }
        }
        string? workbook = null;
        using (var rels = OpenXml("_rels/.rels"))
        {
            while (rels is not null && rels.Read())
                if (rels.NodeType == XmlNodeType.Element && rels.LocalName == "Relationship"
                    && (rels.GetAttribute("Type") ?? "").EndsWith("/officeDocument", StringComparison.Ordinal))
                {
                    if (string.Equals(rels.GetAttribute("TargetMode"), "External", StringComparison.OrdinalIgnoreCase)) throw Malformed();
                    workbook = Resolve("", rels.GetAttribute("Target") ?? "");
                }
        }
        workbook ??= declared is null ? null : Resolve("", declared);
        if (workbook is null) throw KeelImportException.Bad(ImportMessageCodes.UnsupportedFormat);
        var dot = workbook.LastIndexOf('.');
        var contentType = overrides.GetValueOrDefault(workbook) ?? (dot < 0 ? null : defaults.GetValueOrDefault(workbook[(dot + 1)..]));
        return contentType == MainContentType ? workbook : throw KeelImportException.Bad(ImportMessageCodes.UnsupportedFormat);
    }

    private void ReadWorkbook(string workbookPath)
    {
        var folder = workbookPath[..(workbookPath.LastIndexOf('/') + 1)];
        var rels = new Dictionary<string, (string Type, string Target)>(StringComparer.Ordinal);
        using (var reader = OpenXml(folder + "_rels/" + workbookPath[folder.Length..] + ".rels"))
        {
            while (reader is not null && reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "Relationship") continue;
                if (string.Equals(reader.GetAttribute("TargetMode"), "External", StringComparison.OrdinalIgnoreCase)) throw Malformed();
                rels[reader.GetAttribute("Id") ?? ""] = (reader.GetAttribute("Type") ?? "", Resolve(folder, reader.GetAttribute("Target") ?? ""));
            }
        }
        foreach (var (type, target) in rels.Values)
            if (type.EndsWith("/sharedStrings", StringComparison.Ordinal)) SharedStringsPath = target;
        using var wb = OpenXml(workbookPath) ?? throw Malformed();
        while (wb.Read())
        {
            if (wb.NodeType != XmlNodeType.Element) continue;
            if (wb.LocalName == "workbookPr")
                Date1904 = wb.GetAttribute("date1904") is "1" or "true";
            else if (wb.LocalName == "sheet" && Sheets.Count < 50)
            {
                var state = wb.GetAttribute("state");
                var id = RelationshipId(wb);
                if (state is "hidden" or "veryHidden" || id is null || !rels.TryGetValue(id, out var rel)) continue;
                Sheets.Add((Clip(wb.GetAttribute("name") ?? "Sheet", 31), rel.Target));
            }
        }
        if (Sheets.Count == 0) throw Malformed();
    }

    private static string? RelationshipId(XmlReader reader)
    {
        for (var i = 0; i < reader.AttributeCount; i++)
        {
            reader.MoveToAttribute(i);
            if (reader.LocalName == "id" && reader.NamespaceURI.EndsWith("/relationships", StringComparison.Ordinal))
            {
                var value = reader.Value;
                reader.MoveToElement();
                return value;
            }
        }
        reader.MoveToElement();
        return null;
    }

    /// <summary>
    /// The archive path of a relationship target: relative to <paramref name="folder"/> or absolute (<c>/xl/...</c>). After normalization
    /// it must stay inside <c>xl/</c> (or be <c>xl/...</c> itself for the main part), without <c>..</c> escapes; otherwise malformed.
    /// </summary>
    internal static string Resolve(string folder, string target)
    {
        if (target.Length == 0 || target.Contains('\\') || target.Contains(':') || target.Contains("//", StringComparison.Ordinal)) throw Malformed();
        var path = target[0] == '/' ? target[1..] : folder + target;
        var parts = new List<string>();
        foreach (var segment in path.Split('/'))
        {
            if (segment is "" or ".") continue;
            if (segment == "..")
            {
                if (parts.Count == 0) throw Malformed();
                parts.RemoveAt(parts.Count - 1);
                continue;
            }
            parts.Add(segment);
        }
        if (parts.Count < 2 || parts[0] != "xl") throw Malformed();
        return string.Join('/', parts);
    }

    /// <summary>An XML reader over a part (null when the part does not exist), with the archive guards applied.</summary>
    public XmlReader? OpenXml(string path)
    {
        var entry = _zip.GetEntry(path);
        if (entry is null) return null;
        if (entry.Length > _limits.MaxPartBytes) throw KeelImportException.Bad(ImportMessageCodes.LimitExceeded, ("limit", "uncompressedSize"));
        if (entry.Length > RatioCheckFrom && (entry.CompressedLength == 0 || entry.Length / entry.CompressedLength > _limits.MaxCompressionRatio))
            throw KeelImportException.Bad(ImportMessageCodes.LimitExceeded, ("limit", "compressionRatio"));
        var stream = new LimitedReadStream(entry.Open(), _limits.MaxPartBytes, _inflated);
        return XmlReader.Create(stream, Settings(_limits));
    }

    internal static XmlReaderSettings Settings(ImportLimits limits) => new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersFromEntities = 1024,
        MaxCharactersInDocument = limits.MaxPartBytes,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
        CloseInput = true,
    };

    /// <summary>
    /// The shared strings table: rich-text runs concatenated, phonetic runs ignored, <c>_xHHHH_</c> escapes decoded. Bounded by
    /// MaxSharedStrings, MaxCellChars per string and MaxSharedStringChars in total.
    /// </summary>
    public List<string> ReadSharedStrings()
    {
        var strings = new List<string>();
        if (SharedStringsPath is null) return strings;
        using var reader = OpenXml(SharedStringsPath);
        if (reader is null) return strings;
        long total = 0;
        var text = new StringBuilder();
        var depthPhonetic = -1;
        var inItem = false;
        var more = reader.Read();
        while (more)
        {
            if (reader.NodeType == XmlNodeType.Element)
            {
                switch (reader.LocalName)
                {
                    case "si":
                        inItem = true;
                        text.Clear();
                        if (reader.IsEmptyElement) { Add(""); inItem = false; }
                        break;
                    case "rPh":
                        if (!reader.IsEmptyElement) depthPhonetic = reader.Depth;
                        break;
                    case "t" when inItem && depthPhonetic < 0:
                        text.Append(reader.ReadElementContentAsString()); // advances past </t>
                        if (text.Length > _limits.MaxCellChars * 7L) throw TooLong();
                        more = !reader.EOF;
                        continue;
                }
            }
            else if (reader.NodeType == XmlNodeType.EndElement)
            {
                if (reader.LocalName == "rPh" && reader.Depth == depthPhonetic) depthPhonetic = -1;
                else if (reader.LocalName == "si" && inItem) { Add(Unescape(text.ToString())); inItem = false; }
            }
            more = reader.Read();
        }
        return strings;

        void Add(string s)
        {
            if (strings.Count >= _limits.MaxSharedStrings) throw KeelImportException.Bad(ImportMessageCodes.LimitExceeded, ("limit", "sharedStrings"));
            if (s.Length > _limits.MaxCellChars) throw TooLong();
            total += s.Length;
            if (total > _limits.MaxSharedStringChars) throw KeelImportException.Bad(ImportMessageCodes.LimitExceeded, ("limit", "sharedStrings"));
            strings.Add(s);
        }

        static KeelImportException TooLong() => KeelImportException.Bad(ImportMessageCodes.LimitExceeded, ("limit", "cellChars"));
    }

    /// <summary>Decodes OOXML <c>_xHHHH_</c> escapes (a NUL stays a NUL and becomes a cell error later).</summary>
    internal static string Unescape(string s)
    {
        if (!s.Contains("_x", StringComparison.Ordinal)) return s;
        var sb = new StringBuilder(s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] == '_' && i + 6 < s.Length && s[i + 1] == 'x' && s[i + 6] == '_'
                && ushort.TryParse(s.AsSpan(i + 2, 4), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code))
            {
                sb.Append((char)code);
                i += 6;
                continue;
            }
            sb.Append(s[i]);
        }
        return sb.ToString();
    }

    private static string Clip(string s, int max) => s.Length > max ? s[..max] : s;

    public void Dispose() => _zip.Dispose();
}
