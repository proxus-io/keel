using System.IO.Compression;
using System.Text;
using Keel.Runtime.I18n;
using Keel.Runtime.Import;

namespace Keel.Runtime.Tests;

/// <summary>CSV and XLSX readers: formats, encodings, cell types and the hardening limits (fixtures built in memory; nothing binary committed).</summary>
public sealed class ImportReaderTests
{
    private static readonly ImportLimits Limits = ImportLimits.Default;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal static async Task<List<TabularRow>> ReadAll(byte[] bytes, TabularOptions? options = null, ImportLimits? limits = null)
    {
        var format = ImportFormat.Detect(bytes.AsSpan(0, Math.Min(8, bytes.Length)));
        await using var reader = await TabularReaders.OpenAsync(new MemoryStream(bytes), format, options ?? new TabularOptions(), limits ?? Limits, Ct);
        var rows = new List<TabularRow>();
        while (await reader.ReadAsync(Ct) is { } row) rows.Add(row);
        return rows;
    }

    private static async Task<KeelImportException> Fails(byte[] bytes, TabularOptions? options = null, ImportLimits? limits = null) =>
        await Assert.ThrowsAsync<KeelImportException>(() => ReadAll(bytes, options, limits));

    private static string Limit(KeelImportException ex) => ex.Args.Single(a => a.Name == "limit").Value;

    // ------------------------------------------------------------------ CSV

    [Fact]
    public async Task Csv_Quotes_EmbeddedNewlines_Bom_AndDelimiterDetection()
    {
        var csv = "﻿Sku;Name;Note\r\nA;\"Pen; blue\";\"say \"\"hi\"\"\"\r\nB;\"two\r\nlines\";\r\n\r\nC;x;y\r\n";
        var rows = await ReadAll(Encoding.UTF8.GetBytes(csv));
        Assert.Equal(4, rows.Count);
        Assert.Equal("Pen; blue", rows[1][1].Text);
        Assert.Equal("say \"hi\"", rows[1][2].Text);
        Assert.Equal("two\r\nlines", rows[2][1].Text);
        Assert.True(rows[2][2].IsEmpty);
        Assert.Equal(5, rows[3].Number); // the empty line is skipped, its number kept
    }

    [Fact]
    public async Task Csv_LegacyTurkishCodePage_AndUtf16()
    {
        var text = "Ad,Şehir\r\nİpek,Muğla\r\n";
        var cp1254 = LegacyEncodings.Windows1254.GetBytes(text);
        var rows = await ReadAll(cp1254, new TabularOptions(Locale: "tr"));
        Assert.Equal("Şehir", rows[0][1].Text);
        Assert.Equal("Muğla", rows[1][1].Text);
        var utf16 = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes(text)).ToArray();
        Assert.Equal("İpek", (await ReadAll(utf16))[1][0].Text);
    }

    [Fact]
    public async Task Csv_Limits_And_Malformed()
    {
        var wide = string.Join(',', Enumerable.Range(0, 120).Select(i => "c" + i));
        Assert.Equal(ImportMessageCodes.TooManyColumns, (await Fails(Encoding.UTF8.GetBytes(wide + "\r\n"))).Code);
        var open = await Fails(Encoding.UTF8.GetBytes("a,b\r\n1,2\r\n3,\"never closed\r\n"));
        Assert.Equal(ImportMessageCodes.Malformed, open.Code);
        Assert.Equal("3", open.Args.Single(a => a.Name == "line").Value);
        var big = await Fails(Encoding.UTF8.GetBytes("a\r\n" + new string('x', 200) + "\r\n"), limits: Limits with { MaxCellChars = 100 });
        Assert.Equal("cellChars", Limit(big));
        Assert.Equal(ImportMessageCodes.UnsupportedFormat, Assert.Throws<KeelImportException>(() => ImportFormat.Detect("%PDF-1.7"u8)).Code);
        Assert.Equal(ImportMessageCodes.UnsupportedFormat,
            Assert.Throws<KeelImportException>(() => ImportFormat.Detect([0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1])).Code);
    }

    // ------------------------------------------------------------------ XLSX

    private const string MainType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml";
    private const string Ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string RelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    internal static byte[] Xlsx(string sheetData, string? sharedStrings = null, string mainType = MainType, string workbookPr = "",
        string sheetTarget = "worksheets/sheet1.xml", int extraEntries = 0, Action<ZipArchive>? more = null)
    {
        var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string path, string content)
            {
                using var w = new StreamWriter(zip.CreateEntry(path).Open(), new UTF8Encoding(false));
                w.Write(content);
            }
            Add("[Content_Types].xml", $"""<?xml version="1.0"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Override PartName="/xl/workbook.xml" ContentType="{mainType}"/></Types>""");
            Add("_rels/.rels", """<?xml version="1.0"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="r1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>""");
            Add("xl/workbook.xml", $"""<?xml version="1.0"?><workbook xmlns="{Ns}" xmlns:r="{RelNs}">{workbookPr}<sheets><sheet name="Hidden" sheetId="2" state="hidden" r:id="rId2"/><sheet name="Data" sheetId="1" r:id="rId1"/></sheets></workbook>""");
            Add("xl/_rels/workbook.xml.rels", $"""<?xml version="1.0"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="{RelNs}/worksheet" Target="{sheetTarget}"/><Relationship Id="rId2" Type="{RelNs}/worksheet" Target="worksheets/sheet1.xml"/><Relationship Id="rId3" Type="{RelNs}/sharedStrings" Target="sharedStrings.xml"/></Relationships>""");
            Add("xl/worksheets/sheet1.xml", $"""<?xml version="1.0"?><worksheet xmlns="{Ns}"><sheetData>{sheetData}</sheetData></worksheet>""");
            if (sharedStrings is not null) Add("xl/sharedStrings.xml", sharedStrings);
            for (var i = 0; i < extraEntries; i++) Add($"xl/media/x{i}.txt", "x");
            more?.Invoke(zip);
        }
        return buffer.ToArray();
    }

    private static string Sst(params string[] items) =>
        $"""<?xml version="1.0"?><sst xmlns="{Ns}">{string.Concat(items.Select(i => $"<si><t>{i}</t></si>"))}</sst>""";

    [Fact]
    public async Task Xlsx_CellTypes_SharedAndInlineStrings_Formulas_HiddenSheetsSkipped()
    {
        var sheet = """
            <row r="1"><c r="A1" t="s"><v>0</v></c><c r="B1" t="s"><v>1</v></c><c r="C1" t="inlineStr"><is><t>Inline</t></is></c></row>
            <row r="3"><c r="A3"><v>12.5</v></c><c r="C3" t="b"><v>1</v></c><c r="D3" t="e"><v>#N/A</v></c><c r="E3"><f>A3*2</f><v>25</v></c><c r="F3"><f>A3*3</f></c></row>
            """;
        await using var reader = await TabularReaders.OpenAsync(new MemoryStream(Xlsx(sheet, Sst("Sku", "Name"))), ImportFileFormat.Xlsx,
            new TabularOptions(), Limits, Ct);
        Assert.Equal(["Data"], reader.Sheets);
        var header = (await reader.ReadAsync(Ct))!;
        Assert.Equal("Sku", header[0].Text);
        Assert.Equal("Inline", header[2].Text);
        var row = (await reader.ReadAsync(Ct))!;
        Assert.Equal(3, row.Number);
        Assert.Equal(CellKind.Number, row[0].Kind);
        Assert.Equal(12.5, row[0].Number);
        Assert.True(row[1].IsEmpty);
        Assert.Equal(CellKind.Boolean, row[2].Kind);
        Assert.Equal(CellKind.Error, row[3].Kind);
        Assert.True(row[4].Formula);
        Assert.Equal(25, row[4].Number);
        Assert.Equal(CellKind.Error, row[5].Kind);
        Assert.Null(row[5].Text);
        Assert.Null(await reader.ReadAsync(Ct));
    }

    [Fact]
    public async Task Xlsx_RejectsMacroAndBinaryWorkbooks_AndEscapingTargets()
    {
        Assert.Equal(ImportMessageCodes.UnsupportedFormat,
            (await Fails(Xlsx("", mainType: "application/vnd.ms-excel.sheet.macroEnabled.main+xml"))).Code);
        Assert.Equal(ImportMessageCodes.Malformed, (await Fails(Xlsx("", sheetTarget: "../../etc/passwd"))).Code);
        Assert.Equal(ImportMessageCodes.Malformed, (await Fails(Xlsx("", sheetTarget: "/etc/passwd"))).Code);
    }

    [Fact]
    public async Task Xlsx_Xxe_And_BillionLaughs_AreMalformed_WithoutResolving()
    {
        var marker = Path.Combine(Path.GetTempPath(), "keel-xxe-" + Guid.NewGuid().ToString("N") + ".txt");
        await File.WriteAllTextAsync(marker, "SECRET-MARKER", Ct);
        try
        {
            var xxe = $"""<?xml version="1.0"?><!DOCTYPE x [<!ENTITY e SYSTEM "file://{marker}">]><sst xmlns="{Ns}"><si><t>&e;</t></si></sst>""";
            var ex = await Fails(Xlsx("""<row r="1"><c r="A1" t="s"><v>0</v></c></row>""", xxe));
            Assert.Equal(ImportMessageCodes.Malformed, ex.Code);
            Assert.DoesNotContain("SECRET-MARKER", ex.Message);
        }
        finally
        {
            File.Delete(marker);
        }
        var lol = $"""<?xml version="1.0"?><!DOCTYPE l [<!ENTITY a "aaaaaaaaaa"><!ENTITY b "&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;"><!ENTITY c "&b;&b;&b;&b;&b;&b;&b;&b;&b;&b;">]><sst xmlns="{Ns}"><si><t>&c;</t></si></sst>""";
        Assert.Equal(ImportMessageCodes.Malformed, (await Fails(Xlsx("""<row r="1"><c r="A1" t="s"><v>0</v></c></row>""", lol))).Code);
    }

    [Fact]
    public async Task Xlsx_ZipBomb_Ratio_Entries_SharedStrings_AreLimited()
    {
        // ~300 MB of repeated rows deflated to well under 1 MB: rejected on the declared size or while inflating, quickly.
        var bomb = Xlsx("", more: zip =>
        {
            using var s = zip.CreateEntry("xl/worksheets/big.xml", CompressionLevel.Fastest).Open();
            var chunk = new byte[1 << 20];
            for (var i = 0; i < 300; i++) s.Write(chunk);
        }, sheetTarget: "worksheets/big.xml");
        var started = System.Diagnostics.Stopwatch.StartNew();
        var ex = await Fails(bomb);
        Assert.Equal(ImportMessageCodes.LimitExceeded, ex.Code);
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(5));

        var ratio = await Fails(Xlsx("", more: zip =>
        {
            using var s = zip.CreateEntry("xl/worksheets/r.xml", CompressionLevel.Optimal).Open();
            s.Write(new byte[2 << 20]);
        }, sheetTarget: "worksheets/r.xml"));
        Assert.Equal("compressionRatio", Limit(ratio));

        Assert.Equal("entries", Limit(await Fails(Xlsx("", extraEntries: 30), limits: Limits with { MaxZipEntries = 20 })));
        var many = await Fails(Xlsx("""<row r="1"><c r="A1" t="s"><v>0</v></c></row>""", Sst([.. Enumerable.Range(0, 50).Select(i => "s" + i)])),
            limits: Limits with { MaxSharedStrings = 10 });
        Assert.Equal("sharedStrings", Limit(many));
    }
}
