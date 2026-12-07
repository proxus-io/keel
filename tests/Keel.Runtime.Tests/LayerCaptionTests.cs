using Keel.Runtime.Views;
using Keel.Views;

namespace Keel.Runtime.Tests;

/// <summary>Per-locale captions in view layers: parsing, validation, round trip, merge and the locale fallback chain.</summary>
public sealed class LayerCaptionTests
{
    private static readonly ViewRegistry Views = ViewRegistry.Build(Registry);
    private const string ProductDetail = "Inventory.Product.DetailView";

    private static ViewDefinition Merge(string opsJson)
    {
        var result = ViewMerger.Merge(Registry, Views.Views,
            [new ViewLayer("tenant", "", new Dictionary<string, IReadOnlyList<ViewOp>> { [ProductDetail] = ViewDiffJson.ParseOps(opsJson) })]);
        Assert.Empty(result.Issues);
        return result.Views[ProductDetail];
    }

    [Fact]
    public void SetProp_WithLocaleObject_KeepsTranslations_AndEnglishFallback()
    {
        var v = Merge("""
            [{"op":"setProp","id":"tab:Pricing","prop":"caption","value":{"tr":"Fiyatlar","EN":"Prices","de-ch":"Preise (CH)"}},
             {"op":"setProp","id":"$view","prop":"caption","value":{"tr":"Ürün kartı"}}]
            """);
        var tab = v.Root.Descendants().Single(n => n.Id == "tab:Pricing");
        Assert.Equal("Prices", tab.Caption);
        Assert.Equal(CaptionSource.Layer, tab.CaptionSource);
        Assert.Equal(["tr", "en", "de-CH"], tab.Captions!.Keys);
        Assert.Equal("Ürün kartı", v.Caption); // no en: the first entry
        Assert.Equal("Fiyatlar", LayerCaptions.Resolve(tab.Captions, "tr", tab.Caption));
        Assert.Equal("Fiyatlar", LayerCaptions.Resolve(tab.Captions, "tr-TR", tab.Caption)); // language part
        Assert.Equal("Preise (CH)", LayerCaptions.Resolve(tab.Captions, "de-CH", tab.Caption));
        Assert.Equal("Prices", LayerCaptions.Resolve(tab.Captions, "de", tab.Caption)); // en fallback
        Assert.Equal("Prices", LayerCaptions.Resolve(tab.Captions, "fr", tab.Caption));
    }

    [Fact]
    public void PlainString_ClearsTranslations_AndNodesCarryThem()
    {
        var v = Merge("""
            [{"op":"setProp","id":"tab:Pricing","prop":"caption","value":{"en":"Prices","tr":"Fiyatlar"}},
             {"op":"setProp","id":"tab:Pricing","prop":"caption","value":"Pricing!"},
             {"op":"insertFirst","parent":"group:Identity","node":{"type":"group","id":"group:Notes","caption":{"en":"Notes","tr":"Notlar"},"children":[]}}]
            """);
        var tab = v.Root.Descendants().Single(n => n.Id == "tab:Pricing");
        Assert.Equal("Pricing!", tab.Caption);
        Assert.Null(tab.Captions);
        var notes = v.Root.Descendants().Single(n => n.Id == "group:Notes");
        Assert.Equal("Notlar", LayerCaptions.Resolve(notes.Captions, "tr", notes.Caption));
    }

    [Fact]
    public void RoundTrip_WritesObjects()
    {
        const string json = """[{"op":"setProp","id":"$view","prop":"caption","value":{"en":"A","tr":"B"}},{"op":"insertFirst","parent":"group:Identity","node":{"type":"group","id":"group:X","caption":{"en":"X","de":"Y"}}}]""";
        Assert.Equal(json, ViewDiffJson.ToJson(ViewDiffJson.ParseOps(json)));
        Assert.Equal("""[{"op":"setProp","id":"$view","prop":"caption","value":"A"}]""",
            ViewDiffJson.ToJson(ViewDiffJson.ParseOps("""[{"op":"setProp","id":"$view","prop":"caption","value":"A"}]""")));
    }

    [Theory]
    [InlineData("""{}""")]                                   // empty
    [InlineData("""{"english":"x"}""")]                      // not a tag
    [InlineData("""{"en":"a","EN":"b"}""")]                  // duplicate after canonical case
    [InlineData("""{"en":1}""")]                             // not a string
    [InlineData("""{"en":"a\u0000"}""")]                     // not storable
    public void InvalidCaptionObjects_Are400(string caption)
    {
        Assert.Throws<CriteriaFormatException>(() =>
            ViewDiffJson.ParseOps("""[{"op":"setProp","id":"$view","prop":"caption","value":""" + caption + "}]"));
        Assert.Throws<CriteriaFormatException>(() =>
            ViewDiffJson.ParseOps("""[{"op":"insertFirst","parent":"$root","node":{"type":"group","id":"group:X","caption":""" + caption + "}}]"));
    }

    [Fact]
    public void LimitsLanguagesAndLength()
    {
        var many = "{" + string.Join(",", Enumerable.Range(0, LayerCaptions.MaxLocales + 1).Select(i => $"\"x{(char)('a' + i % 26)}{(char)('a' + i / 26)}\":\"t\"")) + "}";
        Assert.Throws<CriteriaFormatException>(() => ViewDiffJson.ParseOps("""[{"op":"setProp","id":"$view","prop":"caption","value":""" + many + "}]"));
        var tooLong = "{\"en\":\"" + new string('a', ViewRules.MaxCaptionLength + 1) + "\"}";
        Assert.Throws<CriteriaFormatException>(() => ViewDiffJson.ParseOps("""[{"op":"setProp","id":"$view","prop":"caption","value":""" + tooLong + "}]"));
    }

    [Fact]
    public void LocaleObject_OnOtherProps_IsInvalidValue()
    {
        var result = ViewMerger.Merge(Registry, Views.Views, [new ViewLayer("tenant", "", new Dictionary<string, IReadOnlyList<ViewOp>>
        {
            [ProductDetail] = ViewDiffJson.ParseOps("""[{"op":"setProp","id":"Price","prop":"editorAlias","value":{"en":"x"}}]"""),
        })]);
        Assert.Equal(ViewMergeCodes.InvalidValue, Assert.Single(result.Issues).Code);
    }
}
