using Keel.Generated;
using Keel.I18n;
using Keel.Runtime.Data;
using Keel.Runtime.I18n;
using Keel.Runtime.Views;
using Keel.Views;

namespace Keel.Runtime.Tests;

/// <summary>Translation catalog, text sources, message formatting, caption provenance and the shipped Turkish sample texts.</summary>
public sealed class I18nTests
{
    private static readonly TranslationCatalog Catalog = new([.. KeelModules.All.SelectMany(m => m.Translations)]);

    [Fact]
    public void SampleModules_ShipTurkish_AndEveryKeyIsKnown()
    {
        Assert.Equal(["en", "tr"], Catalog.Locales);
        var tr = Catalog.For("tr");
        Assert.Equal("Ürün", tr.Entity(Product.Descriptor));
        Assert.Equal("Fiyat", tr.Member(Product.Descriptor.FindMember("Price")!));
        Assert.Equal("Üretimden kalktı", tr.Enum(Product.Descriptor.FindMember("Status")!.Id, Product.Descriptor.FindMember("Status")!.EnumValues[2]));
        Assert.Equal("Satış", tr.Nav("Sales"));
        Assert.Equal("Genel", tr.Nav("Default"));
        Assert.Empty(TranslationKeys.Unknown(Catalog, Registry, ViewRegistry.Build(Registry)));
        // Every entity, member, enum value, collection and action of the samples has a Turkish caption.
        var keys = Catalog.KeysOf("tr").ToHashSet(StringComparer.Ordinal);
        var missing = Registry.Entities.Concat(Registry.ParametersObjects)
            .SelectMany(e => new[] { TextSource.Keys.Entity(e.Id) }
                .Concat(e.Members.Select(m => TextSource.Keys.Member(m.Id)))
                .Concat(e.Members.SelectMany(m => m.EnumValues.Select(v => TextSource.Keys.Enum(m.Id, v.Name))))
                .Concat(e.Collections.Select(c => TextSource.Keys.Collection(c.Id)))
                .Concat(e.Calculated.Select(c => TextSource.Keys.Calculated(c.Id))))
            .Concat(Registry.Actions.Concat(Registry.AppActions).Select(a => TextSource.Keys.Action(a.Id)))
            .Where(k => !keys.Contains(k)).ToList();
        Assert.Empty(missing);
        // Every framework message has a Turkish text.
        Assert.Empty(MessageCodes.English.Keys.Except(BuiltInTranslations.TurkishCodes));
    }

    [Fact]
    public void FallbackChain_RegionThenLanguageThenDefaultThenLiteral_AndHostOverrideWins()
    {
        var host = TranslationJson.Parse("tr-TR", """{"keelI18n":1,"messages":{"entity:Inventory.Product":"Mamul","msg:x.only":"yalnız TR"}}""");
        var catalog = new TranslationCatalog([.. KeelModules.All.SelectMany(m => m.Translations), host]);
        Assert.Equal(["en", "tr", "tr-TR"], catalog.Locales);
        var trTr = catalog.For("tr-tr");
        Assert.Equal("tr-TR", trTr.Locale);
        Assert.Equal("Mamul", trTr.Entity(Product.Descriptor));                        // region (host) wins
        Assert.Equal("Fiyat", trTr.Member(Product.Descriptor.FindMember("Price")!));   // language
        Assert.Equal("Fiyat", catalog.For("tr-CY").Member(Product.Descriptor.FindMember("Price")!)); // unknown region ⇒ language
        Assert.Equal("Field 'X' is required.", catalog.For("tr-TR").Message("nope", "Field '{member}' is required.", ("member", "X")));
        Assert.Equal("Product", catalog.For("de").Entity(Product.Descriptor));         // unsupported ⇒ default (en) ⇒ literal
        Assert.Equal("en", catalog.For("de").Locale);
        Assert.Equal("en", catalog.For("<script>").Locale);
        Assert.Null(catalog.Match("tr-Latn-TR"));
    }

    [Theory]
    [InlineData("""{"keelI18n":2,"messages":{}}""")]
    [InlineData("""{"keelI18n":1,"messages":{"a":1}}""")]
    [InlineData("""{"keelI18n":1,"messages":{"a":"x","a":"y"}}""")]
    [InlineData("""{"keelI18n":1,"messages":{},"extra":true}""")]
    [InlineData("""{"messages":{}}""")]
    [InlineData("""{"keelI18n":1,"messages":{""")]
    public void TranslationJson_IsStrict(string json) => Assert.Throws<FormatException>(() => TranslationJson.Parse("tr", json));

    [Fact]
    public void Format_ReplacesKnownPlaceholders_Only()
    {
        Assert.Equal("a 1 {b} c", TextSource.Format("a {x} {b} c", [("x", "1")]));
        Assert.Equal("{x", TextSource.Format("{x", [("x", "1")]));
        Assert.Equal("no args", TextSource.Format("no args", []));
    }

    [Fact]
    public void MemberRules_InTurkish_UseTranslatedCaptions_AndInvariantNumbers()
    {
        var tr = Catalog.For("tr");
        var price = Product.Descriptor.FindMember("Price")!;
        Assert.Equal($"'Fiyat' alanı en fazla {price.Scale ?? 4} ondalık basamak içerebilir.", MemberRules.Check(price, 1.123456789m, false, tr));
        var percent = Registry.ParametersObjects.Single(p => p.Name == "PriceAdjustment").FindMember("Percent")!;
        Assert.Equal("'Değişim (%)' alanı -90 ile 500 arasında olmalıdır.", MemberRules.Check(percent, 501m, true, tr));
        Assert.Equal("Field 'Percent' must be between -90 and 500.", MemberRules.Check(percent, 501m, true));
        Assert.Equal("'Ad' alanı zorunludur.", MemberRules.Check(Product.Descriptor.FindMember("Name")!, null, true, tr));
    }

    [Fact]
    public void CaptionSource_DefaultForModel_CodeForFluent_LayerForDatabaseDiffs()
    {
        var views = ViewRegistry.Build(Registry);
        var detail = views.Find(ViewIds.For(Product.EntityId, ViewKind.Detail))!;
        Assert.Equal(CaptionSource.Code, detail.Root.Descendants().Single(n => n.Id == "group:Identity").CaptionSource);
        var category = views.Find(ViewIds.For(Category.EntityId, ViewKind.Detail))!;
        Assert.Equal(CaptionSource.Default, category.Root.Descendants().Single(n => n.Id == "tab:Products").CaptionSource);

        var ops = ViewDiffJson.ParseLayer("""
            {"keelViews":1,"views":{"Inventory.Product.DetailView":[{"op":"setProp","id":"group:Identity","prop":"caption","value":"Kimlik (kiracı)"}]}}
            """);
        var tenant = ViewMerger.Merge(Registry, views.Views, [new ViewLayer("tenant", "t", ops)]).Views[detail.Id];
        var node = tenant.Root.Descendants().Single(n => n.Id == "group:Identity");
        Assert.Equal(("Kimlik (kiracı)", CaptionSource.Layer), (node.Caption, node.CaptionSource));
        var app = ViewMerger.Merge(Registry, views.Views, [new ViewLayer("app", "f", ops)]).Views[detail.Id];
        Assert.Equal(CaptionSource.Code, app.Root.Descendants().Single(n => n.Id == "group:Identity").CaptionSource);
    }

    [Fact]
    public void ModuleManifest_EmbedsTranslationsAsLiterals()
    {
        var inventory = KeelModules.All.Single(m => m.Name == "Inventory");
        var tr = Assert.Single(inventory.Translations);
        Assert.Equal("tr", tr.Locale);
        Assert.Contains(new TranslationEntry("entity:Inventory.Product", "Ürün"), tr.Entries);
        Assert.Empty(KeelModules.All.Single(m => m.Name == "Security").Translations);
    }
}
