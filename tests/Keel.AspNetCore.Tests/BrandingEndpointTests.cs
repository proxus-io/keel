using System.Net.Http.Headers;
using System.Text;

namespace Keel.AspNetCore.Tests;

/// <summary>/api/branding over HTTP: tokens, validation, concurrency, images (sniffed raster only), safe headers and the meta flag.</summary>
public sealed class BrandingEndpointTests(ApiFixture api)
{
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 0, 0, 1, 0, 1, 0, 0, 0xFF, 0xD9];
    private static readonly byte[] Gif = Encoding.ASCII.GetBytes("GIF89a\x01\0\x01\0\0\0\0;");
    private static readonly byte[] Svg = Encoding.UTF8.GetBytes("""<svg xmlns="http://www.w3.org/2000/svg"><script>alert(1)</script></svg>""");
    private static readonly byte[] Html = Encoding.UTF8.GetBytes("<html><script>alert(1)</script></html>");

    private static HttpRequestMessage Request(HttpMethod method, string url, string? json = null, string? ifMatch = null)
    {
        var request = new HttpRequestMessage(method, url);
        if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        if (ifMatch is not null) request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        return request;
    }

    private static Task<HttpResponseMessage> PutImage(HttpClient client, string slot, byte[] bytes, string type = "image/png")
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = MediaTypeHeaderValue.Parse(type);
        return client.PutAsync($"/api/branding/assets/{slot}", content);
    }

    private static async Task<string[]> ErrorCodes(HttpResponseMessage response, string field)
    {
        var json = await response.Json(HttpStatusCode.BadRequest);
        return [.. json.GetProperty("errorCodes").GetProperty(field).EnumerateArray().Select(e => e.GetString()!)];
    }

    [Fact]
    public async Task Tokens_RoundTrip_WithVersions_AndConditionalRequests()
    {
        var t = new Tenant(api);
        var admin = t.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        var initial = await (await admin.GetAsync("/api/branding")).Json();
        Assert.Equal(0, initial.GetProperty("version").GetInt64());
        Assert.True(initial.GetProperty("canEdit").GetBoolean());
        Assert.False((await (await t.Manager.GetAsync("/api/branding")).Json()).GetProperty("canEdit").GetBoolean());

        var saved = await (await admin.SendAsync(Request(HttpMethod.Put, "/api/branding",
            """{"appName":"Acme Ops","primaryColor":"#1A56DB","radius":"lg","font":"humanist","theme":"touch"}""", "\"0\""))).Json();
        Assert.Equal(1, saved.GetProperty("version").GetInt64());
        Assert.Equal("#1a56db", saved.GetProperty("primaryColor").GetString());
        Assert.Equal("touch", saved.GetProperty("theme").GetString());

        // A stale If-Match is a 409; nothing changes.
        await (await admin.SendAsync(Request(HttpMethod.Put, "/api/branding", """{"appName":"Late"}""", "\"0\""))).Problem(HttpStatusCode.Conflict);

        var first = await t.Manager.GetAsync("/api/branding");
        var etag = first.Headers.ETag!.Tag;
        Assert.True(first.Headers.CacheControl is { Private: true, NoCache: true });
        Assert.Contains("Authorization", first.Headers.Vary);
        var again = new HttpRequestMessage(HttpMethod.Get, "/api/branding");
        again.Headers.TryAddWithoutValidation("If-None-Match", etag);
        Assert.Equal(HttpStatusCode.NotModified, (await t.Manager.SendAsync(again)).StatusCode);

        var reset = await (await admin.SendAsync(Request(HttpMethod.Delete, "/api/branding"))).Json();
        Assert.Equal(0, reset.GetProperty("version").GetInt64());
        Assert.Equal(JsonValueKind.Null, reset.GetProperty("appName").ValueKind);
        var changed = new HttpRequestMessage(HttpMethod.Get, "/api/branding");
        changed.Headers.TryAddWithoutValidation("If-None-Match", etag);
        Assert.Equal(HttpStatusCode.OK, (await t.Manager.SendAsync(changed)).StatusCode);
    }

    [Fact]
    public async Task InvalidTokens_Are400_WithCodes_AndNeverStored()
    {
        var t = new Tenant(api);
        var admin = t.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        Assert.Equal(["keel.branding.color"], await ErrorCodes(await admin.SendAsync(Request(HttpMethod.Put, "/api/branding",
            """{"primaryColor":"red; background:url(https://evil)"}""")), "primaryColor"));
        Assert.Equal(["keel.branding.choice"], await ErrorCodes(await admin.SendAsync(Request(HttpMethod.Put, "/api/branding",
            """{"font":"Comic Sans"}""")), "font"));
        await (await admin.SendAsync(Request(HttpMethod.Put, "/api/branding", """{"css":"body{display:none}"}"""))).Problem(HttpStatusCode.BadRequest);
        await (await admin.SendAsync(Request(HttpMethod.Put, "/api/branding", "{\"appName\":\"" + new string('x', 5000) + "\"}"))).Problem(HttpStatusCode.RequestEntityTooLarge);
        var turkish = Request(HttpMethod.Put, "/api/branding", """{"primaryColor":"x"}""");
        turkish.Headers.Add("X-Keel-Locale", "tr");
        var problem = await (await admin.SendAsync(turkish)).Json(HttpStatusCode.BadRequest);
        Assert.Equal("Rengi #rrggbb biçiminde girin.", problem.GetProperty("errors").GetProperty("primaryColor")[0].GetString());
        Assert.Equal(0, (await (await admin.GetAsync("/api/branding")).Json()).GetProperty("version").GetInt64());
    }

    [Fact]
    public async Task Images_AreSniffedRaster_SizeLimited_AndServedWithSafeHeaders()
    {
        var t = new Tenant(api);
        var admin = t.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        foreach (var (bytes, type) in new[] { (Svg, "image/svg+xml"), (Html, "image/png"), (Gif, "image/gif") })
            Assert.Equal(["keel.branding.image"], await ErrorCodes(await PutImage(admin, "logoLight", bytes, type), "logoLight"));
        await (await PutImage(admin, "logoLight", new byte[300 * 1024])).Problem(HttpStatusCode.RequestEntityTooLarge);
        await (await PutImage(admin, "background", Png)).Problem(HttpStatusCode.NotFound);

        var doc = await (await PutImage(admin, "logoLight", Png, "image/svg+xml")).Json(); // the hint is ignored: the bytes decide
        var image = doc.GetProperty("logoLight");
        Assert.Equal("image/png", image.GetProperty("contentType").GetString());
        var sha = image.GetProperty("sha256").GetString()!;
        Assert.Equal(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Png)), sha);
        Assert.Equal("image/jpeg", (await (await PutImage(admin, "favicon", Jpeg)).Json()).GetProperty("favicon").GetProperty("contentType").GetString());

        var served = await t.Manager.GetAsync($"/api/branding/assets/logoLight?v={sha}");
        Assert.Equal(HttpStatusCode.OK, served.StatusCode);
        Assert.Equal(Png, await served.Content.ReadAsByteArrayAsync());
        Assert.Equal("image/png", served.Content.Headers.ContentType!.MediaType);
        Assert.Equal("nosniff", served.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("default-src 'none'; sandbox", served.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("same-origin", served.Headers.GetValues("Cross-Origin-Resource-Policy").Single());
        Assert.Equal("inline", served.Content.Headers.ContentDisposition!.DispositionType);
        Assert.Contains("immutable", served.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        var stale = await t.Manager.GetAsync("/api/branding/assets/logoLight?v=0000");
        Assert.True(stale.Headers.CacheControl is { Private: true, NoCache: true, MaxAge: null });

        await (await t.Manager.DeleteAsync("/api/branding/assets/logoLight")).Problem(HttpStatusCode.Forbidden);
        Assert.Equal(JsonValueKind.Null, (await (await admin.DeleteAsync("/api/branding/assets/logoLight")).Json()).GetProperty("logoLight").ValueKind);
        await (await t.Manager.GetAsync("/api/branding/assets/logoLight")).Problem(HttpStatusCode.NotFound);
        await (await admin.DeleteAsync("/api/branding/assets/logoLight")).Problem(HttpStatusCode.NotFound);
        // A reset removes the images with the tokens.
        await (await admin.DeleteAsync("/api/branding")).Json();
        await (await t.Manager.GetAsync("/api/branding/assets/favicon")).Problem(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Meta_AnnouncesTheEditor_OnlyToRoleSetsThatMayEdit()
    {
        var t = new Tenant(api);
        var admin = await (await t.As(Guid.CreateVersion7(), SampleRoles.Administrator).GetAsync("/api/meta")).Json();
        Assert.True(admin.GetProperty("branding").GetProperty("canEdit").GetBoolean());
        var manager = await (await t.Manager.GetAsync("/api/meta")).Json();
        Assert.False(manager.TryGetProperty("branding", out _));
        await (await t.Manager.SendAsync(Request(HttpMethod.Put, "/api/branding", """{"appName":"x"}"""))).Problem(HttpStatusCode.Forbidden);
    }
}
