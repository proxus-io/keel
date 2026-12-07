using System.Text;
using Keel.Runtime.I18n;
using Keel.Runtime.Settings;
using Keel.Security;

namespace Keel.Runtime.Tests;

/// <summary>Layered settings: the allow-listed schema, strict layer bodies, lenient stored layers, layering with locks, audit and the capability.</summary>
public sealed class SettingsRulesTests
{
    private static readonly SettingsSchema Schema = SettingsSchema.Create([
        .. BuiltInSettings.Create(["en", "tr"]),
        SettingDescriptor.ForBool("sales.showMargins", "Show margins", "sales", false) with { Scopes = SettingScopes.User },
        SettingDescriptor.ForChoice("sales.region", "Region", "sales", "eu", "eu", "us") with { Scopes = SettingScopes.Tenant },
    ]);

    private static SettingsLayer Parse(string json, SettingScopes layer, SettingsLayer? tenant = null) =>
        SettingsRules.Parse(Encoding.UTF8.GetBytes(json), Schema, layer, tenant);

    private static Dictionary<string, SettingValue> Values(params (string Key, SettingValue Value)[] values) =>
        values.ToDictionary(v => v.Key, v => v.Value, StringComparer.Ordinal);

    [Fact]
    public void BuiltIns_HaveTheDocumentedKeys_AndDefaults()
    {
        Assert.Equal(["ui.theme", "ui.colorScheme", "ui.viewStrategy", "ui.detailOpenMode", "ui.maxTabs", "list.pageSize", "ui.locale",
            "time.zone", "ui.formatLocale", "ui.weekStart", "ui.sortOrder", "money.currency", "ui.unitSystem", "telemetry.defaultRange", "telemetry.livePollSeconds", "telemetry.staleSeconds"],
            BuiltInSettings.Create(["en"]).Select(s => s.Key));
        Assert.Equal(SettingValue.Choice("single"), Schema.Find(BuiltInSettings.ViewStrategy)!.Default);
        Assert.Equal(["page", "drawer", "split"], Schema.Find(BuiltInSettings.DetailOpenMode)!.Choices);
        Assert.Equal(["en", "tr"], Schema.Find(BuiltInSettings.Locale)!.Choices);
        Assert.Null(Schema.Find(BuiltInSettings.Theme)!.Default);
        Assert.Equal(SettingScopes.Tenant, Schema.Find(BuiltInSettings.Currency)!.Scopes);
        Assert.Contains("TRY", Schema.Find(BuiltInSettings.Currency)!.Choices);
        Assert.Equal(SettingValue.Choice("metric"), Schema.Find(BuiltInSettings.UnitSystem)!.Default);
        Assert.Equal(SettingValue.Choice("locale"), Schema.Find(BuiltInSettings.SortOrder)!.Default);
    }

    [Fact]
    public void Parse_AcceptsValidValues_AndTreatsNullAsUnset()
    {
        var layer = Parse("""{"values":{"ui.viewStrategy":"tabs","ui.maxTabs":12,"ui.theme":"industrial-dark","sales.showMargins":true,"ui.locale":null}}""",
            SettingScopes.User);
        Assert.Equal(SettingValue.Choice("tabs"), layer.Values["ui.viewStrategy"]);
        Assert.Equal(SettingValue.Int(12), layer.Values["ui.maxTabs"]);
        Assert.Equal(SettingValue.Token("industrial-dark"), layer.Values["ui.theme"]);
        Assert.Equal(SettingValue.Bool(true), layer.Values["sales.showMargins"]);
        Assert.False(layer.Values.ContainsKey("ui.locale"));
        Assert.Empty(layer.Locked);
        var tenant = Parse("""{"values":{"ui.viewStrategy":"tabs"},"locked":["ui.viewStrategy","ui.detailOpenMode"]}""", SettingScopes.Tenant);
        Assert.Equal(["ui.viewStrategy", "ui.detailOpenMode"], tenant.Locked);
        Assert.True(Parse("{}", SettingScopes.User).IsEmpty);
    }

    [Theory]
    [InlineData("""{"values":{"ui.css":"body{}"}}""", "ui.css", MessageCodes.SettingsUnknown)]
    [InlineData("""{"values":{"ui.viewStrategy":"mdi"}}""", "ui.viewStrategy", MessageCodes.SettingsChoice)]
    [InlineData("""{"values":{"ui.viewStrategy":1}}""", "ui.viewStrategy", MessageCodes.SettingsChoice)]
    [InlineData("""{"values":{"ui.maxTabs":1}}""", "ui.maxTabs", MessageCodes.SettingsRange)]
    [InlineData("""{"values":{"ui.maxTabs":31}}""", "ui.maxTabs", MessageCodes.SettingsRange)]
    [InlineData("""{"values":{"ui.maxTabs":"10"}}""", "ui.maxTabs", MessageCodes.SettingsRange)]
    [InlineData("""{"values":{"ui.maxTabs":2.5}}""", "ui.maxTabs", MessageCodes.SettingsRange)]
    [InlineData("""{"values":{"list.pageSize":100000}}""", "list.pageSize", MessageCodes.SettingsRange)]
    [InlineData("""{"values":{"ui.theme":"url(https://evil)"}}""", "ui.theme", MessageCodes.SettingsChoice)]
    [InlineData("""{"values":{"ui.theme":"Dark"}}""", "ui.theme", MessageCodes.SettingsChoice)]
    [InlineData("""{"values":{"ui.theme":{"a":1}}}""", "ui.theme", MessageCodes.SettingsChoice)]
    [InlineData("""{"values":{"ui.locale":"de"}}""", "ui.locale", MessageCodes.SettingsChoice)]
    [InlineData("""{"values":{"sales.showMargins":"yes"}}""", "sales.showMargins", MessageCodes.SettingsChoice)]
    [InlineData("""{"values":{"sales.region":"us"}}""", "sales.region", MessageCodes.SettingsScope)]
    public void Parse_UserLayer_RejectsEverythingOutsideTheAllowList(string json, string field, string code)
    {
        var ex = Assert.Throws<KeelValidationException>(() => Parse(json, SettingScopes.User));
        Assert.Equal([code], ex.ErrorCodes![field]);
    }

    [Fact]
    public void Parse_ReportsEveryInvalidKey_AndLocalizes()
    {
        var ex = Assert.Throws<KeelValidationException>(() =>
            Parse("""{"values":{"ui.viewStrategy":"x","ui.maxTabs":0,"nope.key":1,"ui.detailOpenMode":"drawer"}}""", SettingScopes.User));
        Assert.Equal(["nope.key", "ui.maxTabs", "ui.viewStrategy"], ex.Errors.Keys.Order(StringComparer.Ordinal));
        var tr = new TranslationCatalog([.. BuiltInTranslations.All]).For("tr");
        var local = Assert.Throws<KeelValidationException>(() =>
            SettingsRules.Parse("""{"values":{"ui.maxTabs":99}}"""u8, Schema, SettingScopes.User, null, tr));
        Assert.Equal("2 ile 30 arasında bir tam sayı girin.", local.Errors["ui.maxTabs"][0]);
    }

    [Fact]
    public void Parse_UserLayer_RejectsLockedKeys_AndTenantOnlyLocks()
    {
        var tenant = Parse("""{"values":{"ui.viewStrategy":"tabs"},"locked":["ui.viewStrategy"]}""", SettingScopes.Tenant);
        var ex = Assert.Throws<KeelValidationException>(() => Parse("""{"values":{"ui.viewStrategy":"single"}}""", SettingScopes.User, tenant));
        Assert.Equal([MessageCodes.SettingsLocked], ex.ErrorCodes!["ui.viewStrategy"]);
        // Unlocked keys and null for a locked key are fine.
        Assert.Single(Parse("""{"values":{"ui.viewStrategy":null,"ui.maxTabs":5}}""", SettingScopes.User, tenant).Values);
        // Users may not send locks; locks name known keys allowed in the organization layer.
        Assert.ThrowsAny<KeelQueryException>(() => Parse("""{"values":{},"locked":["ui.theme"]}""", SettingScopes.User));
        var bad = Assert.Throws<KeelValidationException>(() => Parse("""{"locked":["nope.key","sales.showMargins"]}""", SettingScopes.Tenant));
        Assert.Equal([MessageCodes.SettingsUnknown], bad.ErrorCodes!["nope.key"]);
        Assert.Equal([MessageCodes.SettingsScope], bad.ErrorCodes!["sales.showMargins"]);
    }

    [Theory]
    [InlineData("""{"values":{"ui.theme":"a"},"values":{}}""")]
    [InlineData("""{"values":{"ui.theme":"a","ui.theme":"b"}}""")]
    [InlineData("""{"css":"x"}""")]
    [InlineData("""{"values":[]}""")]
    [InlineData("""{"locked":"ui.theme"}""")]
    [InlineData("""[]""")]
    [InlineData("""{"values":{}} {}""")]
    public void Parse_RejectsMalformedBodies(string json) =>
        Assert.ThrowsAny<KeelQueryException>(() => Parse(json, SettingScopes.Tenant));

    [Fact]
    public void Resolve_UserOverTenantOverAppOverDefault_LockedTenantWins()
    {
        var app = Values(("ui.detailOpenMode", SettingValue.Choice("drawer")), ("list.pageSize", SettingValue.Int(100)));
        var tenant = new SettingsLayer(Values(("ui.viewStrategy", SettingValue.Choice("tabs")), ("list.pageSize", SettingValue.Int(50))),
            ["ui.viewStrategy", "ui.detailOpenMode"]);
        var user = new SettingsLayer(Values(("ui.viewStrategy", SettingValue.Choice("single")), ("ui.detailOpenMode", SettingValue.Choice("split")),
            ("list.pageSize", SettingValue.Int(300)), ("ui.maxTabs", SettingValue.Int(4))), []);
        var r = SettingsRules.Resolve(Schema, app, tenant, user).ToDictionary(x => x.Setting.Key);
        Assert.Equal((SettingValue.Choice("tabs"), SettingSource.Tenant, true), (r["ui.viewStrategy"].Value, r["ui.viewStrategy"].Source, r["ui.viewStrategy"].Locked));
        // Locked without an organization value: the app default applies, the user's value does not.
        Assert.Equal((SettingValue.Choice("drawer"), SettingSource.App, true), (r["ui.detailOpenMode"].Value, r["ui.detailOpenMode"].Source, r["ui.detailOpenMode"].Locked));
        Assert.Equal((SettingValue.Int(300), SettingSource.User), (r["list.pageSize"].Value, r["list.pageSize"].Source));
        Assert.Equal((SettingValue.Int(4), SettingSource.User), (r["ui.maxTabs"].Value, r["ui.maxTabs"].Source));
        Assert.Equal((null, SettingSource.Default), (r["ui.theme"].Value, r["ui.theme"].Source));
        var noUser = SettingsRules.Resolve(Schema, app, tenant, null).ToDictionary(x => x.Setting.Key);
        Assert.Equal((SettingValue.Int(50), SettingSource.Tenant), (noUser["list.pageSize"].Value, noUser["list.pageSize"].Source));
        Assert.Equal((SettingValue.Int(BuiltInSettings.DefaultMaxTabs), SettingSource.Default), (noUser["ui.maxTabs"].Value, noUser["ui.maxTabs"].Source));
    }

    [Fact]
    public void StoredLayers_RoundTrip_AndDropWhatTheSchemaNoLongerAllows()
    {
        var layer = Parse("""{"values":{"ui.maxTabs":7,"ui.theme":"compact","sales.region":"us"},"locked":["sales.region"]}""", SettingScopes.Tenant);
        var json = SettingsRules.ValuesJson(layer.Values);
        Assert.Equal("""{"sales.region":"us","ui.maxTabs":7,"ui.theme":"compact"}""", json);
        Assert.Equal("""["sales.region"]""", SettingsRules.LockedJson(layer.Locked));
        var back = SettingsRules.ReadStored(Schema, json, SettingsRules.LockedJson(layer.Locked));
        Assert.Equal(layer.Values, back.Values);
        Assert.Equal(layer.Locked, back.Locked);
        var stale = SettingsRules.ReadStored(Schema, """{"ui.maxTabs":99,"gone.key":"x","ui.viewStrategy":"tabs","ui.theme":7}""", """["gone.key",5]""");
        Assert.Equal(["ui.viewStrategy"], stale.Values.Keys);
        Assert.Empty(stale.Locked);
    }

    [Fact]
    public void AuditChanges_ListChangedValuesAndLocks()
    {
        var before = new SettingsLayer(Values(("ui.viewStrategy", SettingValue.Choice("single")), ("ui.maxTabs", SettingValue.Int(5))), []);
        var after = new SettingsLayer(Values(("ui.viewStrategy", SettingValue.Choice("tabs")), ("ui.maxTabs", SettingValue.Int(5))), ["ui.viewStrategy"]);
        Assert.Equal("""[{"m":"ui.viewStrategy","o":"single","n":"tabs"},{"m":"locked:ui.viewStrategy","o":"false","n":"true"}]""",
            SettingsRules.AuditChanges(before, after));
    }

    [Fact]
    public void Schema_RejectsBrokenRegistrations()
    {
        Assert.Throws<InvalidOperationException>(() => SettingsSchema.Create([SettingDescriptor.ForBool("nodot", "x", "g", false)]));
        Assert.Throws<InvalidOperationException>(() => SettingsSchema.Create([SettingDescriptor.ForBool("a.b", "x", "g", false), SettingDescriptor.ForBool("a.b", "y", "g", true)]));
        Assert.Throws<InvalidOperationException>(() => SettingsSchema.Create([SettingDescriptor.ForInt("a.b", "x", "g", 50, 1, 10)]));
        Assert.Throws<InvalidOperationException>(() => SettingsSchema.Create([SettingDescriptor.ForChoice("a.b", "x", "g", "c", "a", "b")]));
        Assert.Throws<InvalidOperationException>(() => SettingsSchema.Create([SettingDescriptor.ForChoice("a.b", "x", "g", null, "a b")]));
        Assert.Throws<InvalidOperationException>(() => SettingsSchema.Create([SettingDescriptor.ForBool("a.b", "x", "g", false) with { Scopes = SettingScopes.None }]));
        Assert.Equal(SettingValue.Int(42), SettingsSchema.ParseText(Schema.Find("list.pageSize")!, " 42 "));
        Assert.Null(SettingsSchema.ParseText(Schema.Find("list.pageSize")!, "5"));
        Assert.Equal(SettingValue.Bool(true), SettingsSchema.ParseText(Schema.Find("sales.showMargins")!, "true"));
    }

    [Fact]
    public void EditCapability_AdminOrAllowSettings_DenyWinsEvenOverAdmin()
    {
        var engine = new SecurityEngine(Registry, [.. Roles,
            RoleDefinition.Create("SettingsEditor").AllowSettings().Build(),
            RoleDefinition.Create("NoSettings").DenySettings().Build()]);
        Assert.True(engine.For([SampleRoles.Administrator]).CanEditTenantSettings);
        Assert.True(engine.For(["SettingsEditor"]).CanEditTenantSettings);
        Assert.False(engine.For([SampleRoles.Manager]).CanEditTenantSettings);
        Assert.False(engine.For([SampleRoles.Administrator, "NoSettings"]).CanEditTenantSettings);
        Assert.False(engine.For(["SettingsEditor", "NoSettings"]).CanEditTenantSettings);
    }
}
