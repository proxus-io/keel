using System.Text;
using Keel.Runtime.Branding;
using Keel.Runtime.I18n;
using Keel.Security;

namespace Keel.Runtime.Tests;

/// <summary>Branding tokens: only validated values from allow-lists / strict patterns (never CSS); the edit capability.</summary>
public sealed class BrandingRulesTests
{
    private static BrandingSettings Parse(string json) => BrandingRules.Parse(Encoding.UTF8.GetBytes(json));

    [Fact]
    public void Parse_NormalizesValidTokens()
    {
        var s = Parse("""{"appName":"  Acme Ops ","primaryColor":"#1A56DB","radius":"md","font":"inter","theme":"industrial-dark"}""");
        Assert.Equal(new BrandingSettings("Acme Ops", "#1a56db", "md", "inter", "industrial-dark"), s);
        Assert.Equal(BrandingSettings.Empty, Parse("""{"appName":"","primaryColor":null}"""));
        Assert.True(Parse("{}").IsEmpty);
    }

    [Theory]
    [InlineData("""{"primaryColor":"red"}""", "primaryColor", MessageCodes.BrandingColor)]
    [InlineData("""{"primaryColor":"#12345"}""", "primaryColor", MessageCodes.BrandingColor)]
    [InlineData("""{"primaryColor":"#1234567"}""", "primaryColor", MessageCodes.BrandingColor)]
    [InlineData("""{"primaryColor":"#12g456"}""", "primaryColor", MessageCodes.BrandingColor)]
    [InlineData("""{"primaryColor":"#123456;background:url(x)"}""", "primaryColor", MessageCodes.BrandingColor)]
    [InlineData("""{"radius":"3px"}""", "radius", MessageCodes.BrandingChoice)]
    [InlineData("""{"font":"Comic Sans MS"}""", "font", MessageCodes.BrandingChoice)]
    [InlineData("""{"font":"inter;}body{display:none"}""", "font", MessageCodes.BrandingChoice)]
    [InlineData("""{"theme":"Dark"}""", "theme", MessageCodes.BrandingChoice)]
    [InlineData("""{"theme":"a/../b"}""", "theme", MessageCodes.BrandingChoice)]
    [InlineData("""{"appName":"line\nbreak"}""", "appName", MessageCodes.BrandingText)]
    public void Validate_RejectsEverythingOutsideTheAllowLists(string json, string field, string code)
    {
        var ex = Assert.Throws<KeelValidationException>(() => Parse(json));
        Assert.Equal([code], ex.ErrorCodes![field]);
        Assert.Single(ex.Errors);
    }

    [Fact]
    public void Validate_ReportsEveryInvalidField_AndLongNames()
    {
        var ex = Assert.Throws<KeelValidationException>(() =>
            Parse($$"""{"appName":"{{new string('x', BrandingRules.MaxAppNameLength + 1)}}","primaryColor":"blue","radius":"huge"}"""));
        Assert.Equal(["appName", "primaryColor", "radius"], ex.Errors.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(MessageCodes.ValidationFailed, ex.Code);
    }

    [Theory]
    [InlineData("""{"css":"body{}"}""")]
    [InlineData("""{"primaryColor":"#123456","primaryColor":"#654321"}""")]
    [InlineData("""{"radius":4}""")]
    [InlineData("""[]""")]
    [InlineData("""{"appName":"x"} {}""")]
    public void Parse_RejectsUnknownDuplicateOrMistypedProperties(string json) =>
        Assert.ThrowsAny<KeelQueryException>(() => Parse(json));

    [Fact]
    public void Messages_AreLocalized()
    {
        var tr = new TranslationCatalog([.. BuiltInTranslations.All]).For("tr");
        var ex = Assert.Throws<KeelValidationException>(() => BrandingRules.Parse("""{"primaryColor":"x"}"""u8, tr));
        Assert.Equal("Rengi #rrggbb biçiminde girin.", ex.Errors["primaryColor"][0]);
    }

    [Fact]
    public void Images_AreRasterOnly()
    {
        Assert.True(BrandingRules.IsAllowedImage("image/png"));
        Assert.True(BrandingRules.IsAllowedImage("image/webp"));
        Assert.True(BrandingRules.IsAllowedImage("image/jpeg"));
        Assert.False(BrandingRules.IsAllowedImage("image/gif"));
        Assert.False(BrandingRules.IsAllowedImage("image/svg+xml"));
        Assert.False(BrandingRules.IsAllowedImage(null));
    }

    [Fact]
    public void AuditChanges_ListOnlyChangedTokens_AndImageHashes()
    {
        var before = new BrandingSettings("A", "#000000", null, null, null);
        var after = new BrandingSettings("A", "#ffffff", "md", null, null);
        Assert.Equal("""[{"m":"primaryColor","o":"#000000","n":"#ffffff"},{"m":"radius","o":null,"n":"md"}]""", BrandingRules.AuditChanges(before, after));
        Assert.Equal("""[{"m":"favicon","o":null,"n":"ab"}]""", BrandingRules.AuditImageChange("favicon", null, "ab"));
    }

    [Fact]
    public void EditCapability_AdminOrAllowBranding_DenyWinsEvenOverAdmin()
    {
        var engine = new SecurityEngine(Registry, [.. Roles,
            RoleDefinition.Create("BrandingEditor").AllowBranding().Build(),
            RoleDefinition.Create("NoBranding").DenyBranding().Build()]);
        Assert.True(engine.For([SampleRoles.Administrator]).CanEditBranding);
        Assert.True(engine.For(["BrandingEditor"]).CanEditBranding);
        Assert.False(engine.For([SampleRoles.Manager]).CanEditBranding);
        Assert.False(engine.For([SampleRoles.Administrator, "NoBranding"]).CanEditBranding);
        Assert.False(engine.For(["BrandingEditor", "NoBranding"]).CanEditBranding);
    }
}
