using System.Text;
using Keel.Runtime.I18n;
using Keel.Runtime.Import;
using Keel.Security;

namespace Keel.Runtime.Tests;

/// <summary>Locale-free cell parsing, value conversion, format detection, header matching, the mapping wire and the import rules.</summary>
public sealed class ImportParsingTests
{
    private static EntityDescriptor ProductEntity => Registry.Get(Product.EntityId);
    private static MemberDescriptor M(string name) => ProductEntity.FindMember(name)!;

    [Theory]
    [InlineData("1.234,56", NumberFormat.Comma, "1234.56")]
    [InlineData("1,234.56", NumberFormat.Dot, "1234.56")]
    [InlineData("1234.5", NumberFormat.Comma, "1234.5")]
    [InlineData("12,5", NumberFormat.Comma, "12.5")]
    [InlineData("-0", NumberFormat.Dot, "0")]
    [InlineData("1 234,5", NumberFormat.Comma, "1234.5")]
    [InlineData("1 234,5", NumberFormat.Comma, "1234.5")]
    [InlineData("1e3", NumberFormat.Dot, "1000")]
    public void Decimals_ParseInTheirProfile(string text, NumberFormat format, string expected)
    {
        Assert.True(CellParser.TryDecimal(text, format, out var value), text);
        Assert.Equal(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture), value);
    }

    [Theory]
    [InlineData("1.23.4", NumberFormat.Comma)]
    [InlineData("12%", NumberFormat.Dot)]
    [InlineData("abc", NumberFormat.Dot)]
    [InlineData("1,2,3", NumberFormat.Dot)]
    public void Decimals_RejectInvalidGrouping(string text, NumberFormat format) => Assert.False(CellParser.TryDecimal(text, format, out _));

    [Fact]
    public void Dates_Booleans_Serials()
    {
        Assert.True(CellParser.TryDate("31.12.2026", DateOrder.Dmy, out var d) && d == new DateOnly(2026, 12, 31));
        Assert.True(CellParser.TryDate("12/31/2026", DateOrder.Mdy, out d) && d == new DateOnly(2026, 12, 31));
        Assert.True(CellParser.TryDate("2026-12-31", DateOrder.Mdy, out d) && d == new DateOnly(2026, 12, 31)); // ISO in every profile
        Assert.False(CellParser.TryDate("31.12.26", DateOrder.Dmy, out _)); // 2-digit years are ambiguous
        Assert.True(CellParser.TryBoolean("Evet", out var b) && b);
        Assert.True(CellParser.TryBoolean("no", out b) && !b);
        Assert.True(CellParser.TrySerial(61, false, out var serial) && serial == new DateTime(1900, 3, 1));
        Assert.True(CellParser.TrySerial(59, false, out serial) && serial == new DateTime(1900, 2, 28));
        Assert.True(CellParser.TrySerial(0, true, out serial) && serial == new DateTime(1904, 1, 1));
        var istanbul = TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul");
        Assert.True(CellParser.TryDateTime("2026-06-01 10:00", DateOrder.Ymd, istanbul, out var dt));
        Assert.Equal(new DateTimeOffset(2026, 6, 1, 7, 0, 0, TimeSpan.Zero), dt);
        var berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
        Assert.False(CellParser.TryDateTime("2026-03-29 02:30", DateOrder.Ymd, berlin, out _)); // DST gap
    }

    [Fact]
    public void Converter_TypesEnumsRulesAndSensitiveValues()
    {
        var options = new ImportValueOptions { Numbers = NumberFormat.Comma, Dates = DateOrder.Dmy, Csv = true };
        Assert.Equal(12.5m, new ImportValueConverter(M("Price"), options).Convert(TabularCell.OfText("12,5")).Value);
        var range = new ImportValueConverter(M("Price"), options).Convert(TabularCell.OfText("2000000"));
        Assert.True(range.IsError);
        var status = new ImportValueConverter(M("Status"), options, enumCaptions: [("Active", "Aktif")]);
        Assert.Equal((int)ProductStatus.Active, status.Convert(TabularCell.OfText("aktif")).Value);
        Assert.Equal((int)ProductStatus.Discontinued, status.Convert(TabularCell.OfText("Discontinued")).Value);
        Assert.Equal(ImportMessageCodes.ParseEnum, status.Convert(TabularCell.OfText("nope")).Code);
        Assert.False(new ImportValueConverter(M("Name"), options).Convert(TabularCell.OfText("  ")).Supplied);
        Assert.Null(new ImportValueConverter(M("Name"), options with { ClearEmpty = true }).Convert(TabularCell.Empty).Value);
        Assert.Equal("=1+1", new ImportValueConverter(M("Name"), options).Convert(TabularCell.OfText("'=1+1")).Value); // export guard removed
        var notes = new ImportValueConverter(M("ReleasedOn"), options).Convert(TabularCell.OfText("secret"));
        Assert.Contains(notes.Args!, a => a.Value == "secret");
        Assert.Equal(new DateOnly(2026, 12, 31), new ImportValueConverter(M("ReleasedOn"), options).Convert(new TabularCell(CellKind.Number, null, 46387)).Value);
        Assert.Equal(ImportMessageCodes.FormulaNoValue, new ImportValueConverter(M("Name"), options).Convert(new TabularCell(CellKind.Error, null, 0, true)).Code);
        var category = new ImportValueConverter(M("CategoryId"), options, ReferenceMatch.Display).Convert(TabularCell.OfText("Office"));
        Assert.Equal("Office", category.Value);
    }

    [Fact]
    public void FormatDetection()
    {
        Assert.Equal(NumberFormat.Comma, ImportFormatDetector.Detect(["12,5", "1.234,56", "3"], "en").Numbers);
        Assert.Equal(NumberFormat.Dot, ImportFormatDetector.Detect(["12.5", "1,234.56"], "tr").Numbers);
        var ambiguous = ImportFormatDetector.Detect(["1.234", "2.500"], "en");
        Assert.True(ambiguous.AmbiguousNumbers);
        Assert.Equal(DateOrder.Dmy, ImportFormatDetector.Detect(["31.12.2026"], "en").Dates);
        Assert.Equal(DateOrder.Mdy, ImportFormatDetector.Detect(["12/31/2026"], "tr").Dates);
        Assert.Equal(DateOrder.Mdy, ImportFormatDetector.Detect([], "en").Dates);
    }

    [Theory]
    [InlineData("en-US", false, DateOrder.Mdy)]
    [InlineData("en", false, DateOrder.Mdy)]
    [InlineData("en-GB", false, DateOrder.Dmy)]
    [InlineData("en-CA", false, DateOrder.Ymd)]
    [InlineData("de-DE", true, DateOrder.Dmy)]
    [InlineData("de-CH", false, DateOrder.Dmy)]
    [InlineData("fr-CH", false, DateOrder.Dmy)]
    [InlineData("fr-FR", true, DateOrder.Dmy)]
    [InlineData("tr-TR", true, DateOrder.Dmy)]
    [InlineData("tr", true, DateOrder.Dmy)]
    [InlineData("ja-JP", false, DateOrder.Ymd)]
    [InlineData("sv-SE", true, DateOrder.Ymd)]
    [InlineData("pt-BR", true, DateOrder.Dmy)]
    [InlineData("es-MX", false, DateOrder.Dmy)]
    [InlineData("zh-Hant-TW", false, DateOrder.Ymd)]
    [InlineData("de-CH-u-nu-latn", false, DateOrder.Dmy)]
    [InlineData("de_AT", true, DateOrder.Dmy)]
    [InlineData("", false, DateOrder.Dmy)]
    [InlineData("1x-bad", false, DateOrder.Dmy)]
    public void LocaleFormatRules_DeriveSeparatorAndDateOrderWithoutCultureData(string tag, bool comma, DateOrder order)
    {
        Assert.Equal(comma, LocaleFormatRules.DecimalComma(tag));
        Assert.Equal(order, LocaleFormatRules.DateOrderOf(tag));
    }

    [Fact]
    public void FormatDetection_FallsBackToTheFullFormatLocale()
    {
        // No evidence in the cells (ambiguous numbers, day and month both ≤ 12): the formatting locale decides, not the UI language.
        Assert.Equal(DateOrder.Dmy, ImportFormatDetector.Detect(["01/02/2026"], "en-GB").Dates);
        Assert.Equal(DateOrder.Mdy, ImportFormatDetector.Detect(["01/02/2026"], "en-US").Dates);
        Assert.Equal(NumberFormat.Comma, ImportFormatDetector.Detect(["1.234"], "de-DE").Numbers);
        Assert.Equal(NumberFormat.Dot, ImportFormatDetector.Detect(["1.234"], "de-CH").Numbers);
    }

    [Fact]
    public void HeaderMatcher_MapsNamesCaptionsReferencePathsAndFoldsTurkish()
    {
        var p = As(ProductEntity, SampleRoles.Manager);
        var candidates = ProductEntity.Members.Where(m => ImportRules.Access(p, m) != ImportAccess.None || m.IsKey).ToList();
        var catalog = Keel.Runtime.I18n.TranslationCatalog.Default;
        var matches = HeaderMatcher.Match(["ID", "sku", "NAME*", "Category.Name", "Category", "Errors", "Unknown", "Name"], candidates, Registry, catalog,
            catalog.For("en"), m => ImportRules.MatchModes(Registry, As(SampleRoles.Manager), m));
        Assert.True(matches[0].Member!.IsKey);
        Assert.Equal("Sku", matches[1].Member!.Name);
        Assert.Equal("Name", matches[2].Member!.Name);
        Assert.Equal("CategoryId", matches[3].Member!.Name);
        Assert.Equal(ReferenceMatch.Display, matches[3].Match);
        Assert.True(matches[4].Duplicate);
        Assert.True(matches[5].ErrorsColumn);
        Assert.Null(matches[6].Member);
        Assert.True(matches[7].Duplicate);
        Assert.Equal(HeaderMatcher.Normalize("İSİM"), HeaderMatcher.Normalize("isim"));
    }

    [Fact]
    public void Mapping_IsStrict_AndTheCanonicalFormRoundTripsToTheSameHash()
    {
        var json = """{"columns":[{"index":2,"member":"Price"},{"index":0,"member":"Sku"},{"index":1,"member":null}],"options":{"emptyCells":"clear","trim":false}}""";
        var mapping = ImportMappingRequest.Parse(Encoding.UTF8.GetBytes(json));
        var canonical = mapping.Canonical(NumberFormat.Comma, DateOrder.Dmy, "Europe/Istanbul", true);
        var again = ImportMappingRequest.Parse(Encoding.UTF8.GetBytes(canonical)).Canonical(NumberFormat.Comma, DateOrder.Dmy, "Europe/Istanbul", true);
        Assert.Equal(canonical, again);
        Assert.StartsWith("""{"columns":[{"index":0,"member":"Sku"},{"index":2""", canonical);
        var sha = new byte[32];
        Assert.Equal(ImportMappingRequest.Hash(sha, "E", "{}", canonical), ImportMappingRequest.Hash(sha, "E", "{}", again));
        Assert.NotEqual(ImportMappingRequest.Hash(sha, "E", "{}", canonical), ImportMappingRequest.Hash(sha, "F", "{}", canonical));
        Assert.ThrowsAny<KeelException>(() => ImportMappingRequest.Parse("""{"columns":[],"extra":1}"""u8));
        Assert.ThrowsAny<KeelException>(() => ImportCommitRequest.Parse("""{"mode":"all","hash":"x"}"""u8));
        Assert.ThrowsAny<KeelException>(() => ImportParseSettings.Parse("""{"delimiter":"x"}"""u8));
    }

    [Fact]
    public void Rules_Eligibility_MatchModes_Capability()
    {
        var p = As(ProductEntity, SampleRoles.Manager);
        foreach (var name in new[] { "Id", "UpdatedAt", "PhotoId", "Attributes" }) Assert.Equal(ImportAccess.None, ImportRules.Access(p, M(name)));
        Assert.Equal(ImportAccess.Both, ImportRules.Access(p, M("Price")));
        Assert.Equal(ImportAccess.Create, ImportRules.Access(As(ProductEntity, SampleRoles.Sales), M("Price")) & ImportAccess.Create);
        Assert.True(ImportRules.CanImport(Registry, As(SampleRoles.Manager), ProductEntity));
        Assert.False(ImportRules.CanImport(Registry, As(SampleRoles.Viewer), ProductEntity));
        var line = Registry.Get(PurchaseOrderLine.EntityId);
        Assert.False(ImportRules.IsImportable(Registry, line)); // aggregated part
        var order = Registry.Get(PurchaseOrder.EntityId);
        Assert.Equal(ImportAccess.None, ImportRules.Access(As(order, SampleRoles.Sales), order.FindMember("Status")!)); // state member
        foreach (var auto in new[] { PurchaseOrder.Fields.Number, PurchaseOrder.Fields.ReceiptNumber }) // [AutoNumber]: owned by the numbering
        {
            Assert.False(ImportRules.IsEligible(order.FindMember(auto)!));
            Assert.Equal(ImportAccess.None, ImportRules.Access(As(order, SampleRoles.Administrator), order.FindMember(auto)!));
        }

        var deny = new SecurityEngine(Registry, [.. Roles, RoleDefinition.Create("NoImport").Administrative().DenyImport(Product.EntityId).Build()]);
        Assert.False(ImportRules.CanImport(Registry, deny.For(["NoImport"]), ProductEntity)); // deny wins over administrative
        Assert.True(ImportRules.CanImport(Registry, deny.For(["NoImport"]), Registry.Get(Category.EntityId)));
        Assert.Equal([ReferenceMatch.Display, ReferenceMatch.Id], ImportRules.MatchModes(Registry, As(SampleRoles.Manager), M("CategoryId")));
        Assert.Equal(M("Sku"), ProductEntity.ImportKey);
    }
}
