using Keel.AspNetCore.Auth;
using Keel.AspNetCore.I18n;
using Keel.Runtime.I18n;

namespace Keel.AspNetCore.Tests;

/// <summary>Locale negotiation, meta per locale (cache, ETag, Vary), translated problems and the i18n leak invariants of design §12.</summary>
public sealed class I18nTests(ApiFixture api)
{
    private static readonly TranslationCatalog Catalog = new([.. Keel.Generated.KeelModules.All.SelectMany(m => m.Translations)]);

    private static async Task<HttpResponseMessage> Get(HttpClient client, string url, string? locale = null, string? acceptLanguage = null,
        string? ifNoneMatch = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (locale is not null) request.Headers.TryAddWithoutValidation(LocaleResolver.Header, locale);
        if (acceptLanguage is not null) request.Headers.TryAddWithoutValidation("Accept-Language", acceptLanguage);
        if (ifNoneMatch is not null) request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);
        return await client.SendAsync(request);
    }

    private static JsonElement Entity(JsonElement meta, string id) =>
        meta.GetProperty("entities").EnumerateArray().Single(e => e.GetProperty("id").GetString() == id);

    private static IEnumerable<JsonElement> Nodes(JsonElement node)
    {
        yield return node;
        if (node.TryGetProperty("children", out var children))
            foreach (var c in children.EnumerateArray())
                foreach (var d in Nodes(c)) yield return d;
    }

    [Theory]
    [InlineData(null, null, null, "en")]
    [InlineData("tr", null, null, "tr")]
    [InlineData("TR-tr", null, null, "tr")]          // region not supported ⇒ language
    [InlineData("de", null, "tr-TR,tr;q=0.9", "tr")] // unsupported header ⇒ next source
    [InlineData(null, null, "de-DE,tr;q=0.5,en;q=0.4", "tr")]
    [InlineData(null, null, "en;q=0.2,tr;q=0.8", "tr")]
    [InlineData(null, null, "tr;q=0,en", "en")]
    [InlineData(null, "tr", "en", "tr")]               // claim before Accept-Language
    [InlineData("en", "tr", null, "en")]               // header before claim
    [InlineData(null, null, "*", "en")]
    public void Negotiation_HeaderThenClaimThenAcceptLanguageThenDefault(string? header, string? claim, string? accept, string expected)
    {
        var http = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        if (header is not null) http.Request.Headers[LocaleResolver.Header] = header;
        if (accept is not null) http.Request.Headers.AcceptLanguage = accept;
        var user = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            claim is null ? [] : [new System.Security.Claims.Claim("locale", claim)], "test"));
        Assert.Equal(expected, LocaleResolver.Resolve(http.Request, user, Catalog, "locale"));
    }

    [Fact]
    public async Task Meta_IsTranslated_PerLocale_WithOwnETag_304_AndVary()
    {
        var client = new Tenant(api).Manager;
        var en = await Get(client, "/api/meta");
        var tr = await Get(client, "/api/meta", locale: "tr");
        Assert.NotEqual(en.Headers.ETag!.Tag, tr.Headers.ETag!.Tag);
        Assert.Contains("X-Keel-Locale", string.Join(",", tr.Headers.Vary));
        Assert.Contains("Accept-Language", string.Join(",", tr.Headers.Vary));
        Assert.Equal(HttpStatusCode.NotModified, (await Get(client, "/api/meta", locale: "tr", ifNoneMatch: tr.Headers.ETag.Tag)).StatusCode);
        // Accept-Language also picks the formatting locale (tr-TR), so that document has its own ETag.
        var trAccept = await Get(client, "/api/meta", acceptLanguage: "tr-TR,tr;q=0.9");
        Assert.Equal("tr-TR", (await trAccept.Json()).GetProperty("formatLocale").GetString());
        Assert.Equal(HttpStatusCode.NotModified, (await Get(client, "/api/meta", acceptLanguage: "tr-TR,tr;q=0.9", ifNoneMatch: trAccept.Headers.ETag!.Tag)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Get(client, "/api/meta", ifNoneMatch: tr.Headers.ETag.Tag)).StatusCode);

        var meta = await tr.Json();
        Assert.Equal("tr", meta.GetProperty("locale").GetString());
        Assert.Equal(["en", "tr"], meta.GetProperty("locales").EnumerateArray().Select(l => l.GetString()));
        var product = Entity(meta, Product.EntityId);
        Assert.Equal("Ürün", product.GetProperty("caption").GetString());
        var members = product.GetProperty("members").EnumerateArray().ToDictionary(m => m.GetProperty("name").GetString()!);
        Assert.Equal("Fiyat", members["Price"].GetProperty("caption").GetString());
        Assert.Equal("Kâr marjı", members["Margin"].GetProperty("caption").GetString());
        Assert.Equal(["Taslak", "Aktif", "Üretimden kalktı"], members["Status"].GetProperty("enumValues").EnumerateArray().Select(v => v.GetProperty("caption").GetString()));
        var layout = Nodes(product.GetProperty("detailView").GetProperty("layout")).ToDictionary(n => n.GetProperty("id").GetString()!);
        Assert.Equal("Fiyatlandırma", layout["tab:Pricing"].GetProperty("caption").GetString());
        Assert.Equal("Geçmiş", layout["tab:History"].GetProperty("caption").GetString());
        Assert.Equal("Fiyatı ayarla", product.GetProperty("actions").EnumerateArray().Single(a => a.GetProperty("name").GetString() == "AdjustPrice").GetProperty("caption").GetString());
        Assert.Equal("Hareketler", product.GetProperty("collections").EnumerateArray().Single(c => c.GetProperty("name").GetString() == "Movements").GetProperty("caption").GetString());
        var category = Entity(meta, Category.EntityId);
        Assert.Equal("Ürünler", Nodes(category.GetProperty("detailView").GetProperty("layout")).Single(n => n.GetProperty("id").GetString() == "tab:Products").GetProperty("caption").GetString());
        var nav = meta.GetProperty("navigation").EnumerateArray().ToDictionary(g => g.GetProperty("group").GetString()!, g => g.GetProperty("caption").GetString());
        Assert.Equal(("Genel", "Satış"), (nav["Default"], nav["Sales"]));
        Assert.Equal("Tedarikçi kartı", Entity(meta, Supplier.EntityId).GetProperty("detailView").GetProperty("caption").GetString());

        // Unknown locale ⇒ English (the same document as no locale at all).
        Assert.Equal(en.Headers.ETag.Tag, (await Get(client, "/api/meta", locale: "xx")).Headers.ETag!.Tag);
    }

    [Fact]
    public async Task ViewerMetaInTurkish_NeverContainsCost_NorItsTranslation()
    {
        // Translations are applied after trimming: Viewer cannot read Cost (nor Margin, which depends on it). (Sales may still create
        // Cost, so the member is in Sales' meta as create-only — see MetaTests.Sales_IsTrimmed.)
        var viewer = new Tenant(api).As(Guid.CreateVersion7(), SampleRoles.Viewer);
        var body = Decoded(await (await Get(viewer, "/api/meta", locale: "tr")).Content.ReadAsStringAsync());
        Assert.DoesNotContain("Maliyet", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Kâr marjı", body, StringComparison.Ordinal);
        Assert.DoesNotContain("\"Cost\"", body, StringComparison.Ordinal);
        Assert.Contains("Fiyat", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TenantLayerCaption_StaysLiteral_InTurkish()
    {
        var t = new Tenant(api);
        var admin = t.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        var request = new HttpRequestMessage(HttpMethod.Put, "/api/views/Inventory.Product.DetailView/layers/tenant")
        {
            Content = new StringContent("""{"ops":[{"op":"setProp","id":"tab:Pricing","prop":"caption","value":"Fiyatlar"}]}""",
                System.Text.Encoding.UTF8, "application/json"),
        };
        await (await admin.SendAsync(request)).Json();
        var meta = await (await Get(admin, "/api/meta", locale: "tr")).Json();
        var layout = Nodes(Entity(meta, Product.EntityId).GetProperty("detailView").GetProperty("layout")).ToDictionary(n => n.GetProperty("id").GetString()!);
        Assert.Equal("Fiyatlar", layout["tab:Pricing"].GetProperty("caption").GetString());   // the tenant's own text wins
        Assert.Equal("Kimlik bilgileri", layout["group:Identity"].GetProperty("caption").GetString()); // untouched nodes still translate
    }

    [Fact]
    public async Task TenantLayerCaption_PerLocale_PicksCallerLanguage_WithFallback()
    {
        var t = new Tenant(api);
        var admin = t.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        var request = new HttpRequestMessage(HttpMethod.Put, "/api/views/Inventory.Product.DetailView/layers/tenant")
        {
            Content = new StringContent("""{"ops":[{"op":"setProp","id":"tab:Pricing","prop":"caption","value":{"en":"Prices","tr":"Fiyatlar"}}]}""",
                System.Text.Encoding.UTF8, "application/json"),
        };
        await (await admin.SendAsync(request)).Json();
        string Caption(JsonElement meta) => Nodes(Entity(meta, Product.EntityId).GetProperty("detailView").GetProperty("layout"))
            .Single(n => n.GetProperty("id").GetString() == "tab:Pricing").GetProperty("caption").GetString()!;
        Assert.Equal("Fiyatlar", Caption(await (await Get(admin, "/api/meta", locale: "tr")).Json()));
        Assert.Equal("Prices", Caption(await (await Get(admin, "/api/meta", locale: "en")).Json()));
        var stored = await (await admin.GetAsync("/api/views/Inventory.Product.DetailView/layers/tenant")).Content.ReadAsStringAsync();
        Assert.Contains("Fiyatlar", Decoded(stored), StringComparison.Ordinal); // the stored layer keeps every language
    }

    [Fact]
    public async Task Problems_AreTranslated_WithCodes_AndInvariantNumbers()
    {
        var t = new Tenant(api);
        var viewer = t.As(Guid.CreateVersion7(), SampleRoles.Viewer);
        var forbidden = await (await SendJson(viewer, HttpMethod.Post, $"/api/data/{Product.EntityId}", """{"name":"x"}""", "tr")).Content.ReadAsStringAsync();
        using (var doc = JsonDocument.Parse(forbidden))
        {
            Assert.Equal("keel.forbidden.create", doc.RootElement.GetProperty("code").GetString());
            Assert.Equal("'Ürün' oluşturma izniniz yok.", doc.RootElement.GetProperty("detail").GetString());
        }

        var id = await t.ProductAsync("P", t.ManagerId);
        var response = await SendJson(t.Manager, HttpMethod.Patch, $"/api/data/{Product.EntityId}/{id}", """{"price":1.123456789,"name":""}""", "tr");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = problem.RootElement;
        var errors = root.GetProperty("errors");
        Assert.Contains("ondalık basamak", errors.GetProperty("Price")[0].GetString(), StringComparison.Ordinal);
        Assert.Equal("keel.validation.scale", root.GetProperty("errorCodes").GetProperty("Price")[0].GetString());

        var notFound = Decoded(await (await Get(t.Manager, $"/api/data/{Product.EntityId}/{Guid.CreateVersion7()}", locale: "tr")).Content.ReadAsStringAsync());
        Assert.Contains("Bulunamadı.", notFound, StringComparison.Ordinal);
        var english = await (await Get(t.Manager, $"/api/data/{Product.EntityId}/{Guid.CreateVersion7()}")).Content.ReadAsStringAsync();
        Assert.Contains("Not found.", english, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LocaleClaim_AndTimeZoneClaim_ReachTheMeta()
    {
        var token = KeelDevTokens.Create(api.Auth, Guid.CreateVersion7(), Guid.CreateVersion7(), [SampleRoles.Manager],
            extraClaims: new Dictionary<string, string> { ["locale"] = "tr-TR", ["zoneinfo"] = "Europe/Istanbul" });
        var client = api.Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = Http.Bearer(token);
        var meta = await (await client.GetAsync("/api/meta")).Json();
        Assert.Equal("tr", meta.GetProperty("locale").GetString());
        Assert.Equal("Europe/Istanbul", meta.GetProperty("timeZone").GetString());
    }

    /// <summary>Every property name and string value of a JSON document, unescaped (the writer escapes non-ASCII as \uXXXX).</summary>
    private static string Decoded(string json)
    {
        var sb = new System.Text.StringBuilder();
        void Walk(JsonElement e)
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var p in e.EnumerateObject()) { sb.Append('"').Append(p.Name).Append("\" "); Walk(p.Value); }
                    break;
                case JsonValueKind.Array:
                    foreach (var x in e.EnumerateArray()) Walk(x);
                    break;
                case JsonValueKind.String:
                    sb.Append('"').Append(e.GetString()).Append("\" ");
                    break;
            }
        }
        using var doc = JsonDocument.Parse(json);
        Walk(doc.RootElement);
        return sb.ToString();
    }

    private static Task<HttpResponseMessage> SendJson(HttpClient client, HttpMethod method, string url, string json, string locale)
    {
        var request = new HttpRequestMessage(method, url) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };
        request.Headers.TryAddWithoutValidation(LocaleResolver.Header, locale);
        return client.SendAsync(request);
    }
}
