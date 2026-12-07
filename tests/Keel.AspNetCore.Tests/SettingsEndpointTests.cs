using System.Text;

namespace Keel.AspNetCore.Tests;

/// <summary>/api/settings over HTTP: layering with locks, strict validation, concurrency, conditional GET and the meta flag.</summary>
public sealed class SettingsEndpointTests(ApiFixture api)
{
    private static HttpRequestMessage Request(HttpMethod method, string url, string? json = null, string? ifMatch = null)
    {
        var request = new HttpRequestMessage(method, url);
        if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        if (ifMatch is not null) request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        return request;
    }

    private static JsonElement Entry(JsonElement doc, string key) =>
        doc.GetProperty("settings").EnumerateArray().Single(e => e.GetProperty("key").GetString() == key);

    private static async Task<string[]> ErrorCodes(HttpResponseMessage response, string field)
    {
        var json = await response.Json(HttpStatusCode.BadRequest);
        return [.. json.GetProperty("errorCodes").GetProperty(field).EnumerateArray().Select(e => e.GetString()!)];
    }

    [Fact]
    public async Task Get_DescribesEverySetting_WithDefaultsAndPermissions()
    {
        var t = new Tenant(api);
        var doc = await (await t.Manager.GetAsync("/api/settings")).Json();
        var strategy = Entry(doc, "ui.viewStrategy");
        Assert.Equal("choice", strategy.GetProperty("type").GetString());
        Assert.Equal(["single", "tabs"], strategy.GetProperty("choices").EnumerateArray().Select(c => c.GetString()));
        Assert.Equal(("single", "default", false), (strategy.GetProperty("value").GetString(), strategy.GetProperty("source").GetString(),
            strategy.GetProperty("locked").GetBoolean()));
        Assert.Equal(["tenant", "user"], strategy.GetProperty("scopes").EnumerateArray().Select(c => c.GetString()));
        var tabs = Entry(doc, "ui.maxTabs");
        Assert.Equal((2, 30, 10), (tabs.GetProperty("min").GetInt32(), tabs.GetProperty("max").GetInt32(), tabs.GetProperty("value").GetInt32()));
        Assert.Contains("en", Entry(doc, "ui.locale").GetProperty("choices").EnumerateArray().Select(c => c.GetString()));
        Assert.Equal(JsonValueKind.Null, Entry(doc, "ui.theme").GetProperty("value").ValueKind);
        Assert.Equal((0, 0), (doc.GetProperty("tenantVersion").GetInt32(), doc.GetProperty("userVersion").GetInt32()));
        Assert.Equal((false, true), (doc.GetProperty("canEditTenant").GetBoolean(), doc.GetProperty("canEditUser").GetBoolean()));
        var admin = await (await t.As(Guid.CreateVersion7(), SampleRoles.Administrator).GetAsync("/api/settings")).Json();
        Assert.True(admin.GetProperty("canEditTenant").GetBoolean());
    }

    [Fact]
    public async Task Layers_UserOverTenant_LockedTenantWins_AndResetsRestore()
    {
        var t = new Tenant(api);
        var admin = t.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        var mine = await (await t.Manager.SendAsync(Request(HttpMethod.Put, "/api/settings/user",
            """{"values":{"ui.viewStrategy":"single","ui.detailOpenMode":"split","list.pageSize":100}}"""))).Json();
        Assert.Equal(("split", "user"), (Entry(mine, "ui.detailOpenMode").GetProperty("value").GetString(), Entry(mine, "ui.detailOpenMode").GetProperty("source").GetString()));
        Assert.Equal(1, mine.GetProperty("userVersion").GetInt32());

        var org = await (await admin.SendAsync(Request(HttpMethod.Put, "/api/settings/tenant",
            """{"values":{"ui.viewStrategy":"tabs","ui.detailOpenMode":"drawer"},"locked":["ui.viewStrategy"]}""", "\"0\""))).Json();
        Assert.Equal(1, org.GetProperty("tenantVersion").GetInt32());

        var seen = await (await t.Manager.GetAsync("/api/settings")).Json();
        var strategy = Entry(seen, "ui.viewStrategy");
        Assert.Equal(("tabs", "tenant", true), (strategy.GetProperty("value").GetString(), strategy.GetProperty("source").GetString(), strategy.GetProperty("locked").GetBoolean()));
        Assert.Equal("single", strategy.GetProperty("user").GetString()); // stored, but the lock wins
        Assert.Equal(("split", "user"), (Entry(seen, "ui.detailOpenMode").GetProperty("value").GetString(), Entry(seen, "ui.detailOpenMode").GetProperty("source").GetString()));

        // The user cannot override a locked key; unlocked keys still work.
        Assert.Equal(["keel.settings.locked"], await ErrorCodes(await t.Manager.SendAsync(Request(HttpMethod.Put, "/api/settings/user",
            """{"values":{"ui.viewStrategy":"single"}}""")), "ui.viewStrategy"));
        await (await t.Manager.SendAsync(Request(HttpMethod.Put, "/api/settings/user", """{"values":{"ui.maxTabs":4}}"""))).Json();

        // A stale If-Match is a 409; the reset restores the app defaults for everyone.
        await (await admin.SendAsync(Request(HttpMethod.Put, "/api/settings/tenant", """{"values":{}}""", "\"0\""))).Problem(HttpStatusCode.Conflict);
        var reset = await (await admin.SendAsync(Request(HttpMethod.Delete, "/api/settings/tenant", ifMatch: "\"1\""))).Json();
        Assert.Equal(0, reset.GetProperty("tenantVersion").GetInt32());
        var after = await (await t.Manager.DeleteAsync("/api/settings/user")).Json();
        Assert.Equal(("single", "default"), (Entry(after, "ui.viewStrategy").GetProperty("value").GetString(), Entry(after, "ui.viewStrategy").GetProperty("source").GetString()));
        Assert.Equal(0, after.GetProperty("userVersion").GetInt32());
    }

    [Fact]
    public async Task InvalidBodies_Are400_WithCodes_AndNeverStored()
    {
        var t = new Tenant(api);
        Assert.Equal(["keel.settings.unknown"], await ErrorCodes(await t.Manager.SendAsync(Request(HttpMethod.Put, "/api/settings/user",
            """{"values":{"ui.css":"body{display:none}"}}""")), "ui.css"));
        Assert.Equal(["keel.settings.choice"], await ErrorCodes(await t.Manager.SendAsync(Request(HttpMethod.Put, "/api/settings/user",
            """{"values":{"ui.theme":"x;background:url(https://evil)"}}""")), "ui.theme"));
        Assert.Equal(["keel.settings.range"], await ErrorCodes(await t.Manager.SendAsync(Request(HttpMethod.Put, "/api/settings/user",
            """{"values":{"list.pageSize":1000000}}""")), "list.pageSize"));
        await (await t.Manager.SendAsync(Request(HttpMethod.Put, "/api/settings/user", """{"values":{},"locked":["ui.theme"]}"""))).Problem(HttpStatusCode.BadRequest);
        await (await t.Manager.SendAsync(Request(HttpMethod.Put, "/api/settings/user", "{\"values\":{\"ui.theme\":\"" + new string('a', 20_000) + "\"}}")))
            .Problem(HttpStatusCode.RequestEntityTooLarge);
        var turkish = Request(HttpMethod.Put, "/api/settings/user", """{"values":{"ui.maxTabs":99}}""");
        turkish.Headers.Add("X-Keel-Locale", "tr");
        var problem = await (await t.Manager.SendAsync(turkish)).Json(HttpStatusCode.BadRequest);
        Assert.Equal("2 ile 30 arasında bir tam sayı girin.", problem.GetProperty("errors").GetProperty("ui.maxTabs")[0].GetString());
        Assert.Equal(0, (await (await t.Manager.GetAsync("/api/settings")).Json()).GetProperty("userVersion").GetInt32());
    }

    [Fact]
    public async Task ConditionalGet_IsPerCaller()
    {
        var t = new Tenant(api);
        var first = await t.Manager.GetAsync("/api/settings");
        var etag = first.Headers.ETag!.Tag;
        Assert.True(first.Headers.CacheControl is { Private: true, NoCache: true });
        var again = new HttpRequestMessage(HttpMethod.Get, "/api/settings");
        again.Headers.TryAddWithoutValidation("If-None-Match", etag);
        Assert.Equal(HttpStatusCode.NotModified, (await t.Manager.SendAsync(again)).StatusCode);
        var other = new HttpRequestMessage(HttpMethod.Get, "/api/settings");
        other.Headers.TryAddWithoutValidation("If-None-Match", etag);
        Assert.Equal(HttpStatusCode.OK, (await t.As(Guid.CreateVersion7(), SampleRoles.Manager).SendAsync(other)).StatusCode);
    }

    [Fact]
    public async Task Meta_AnnouncesSettings_AndTenantWritesNeedTheCapability()
    {
        var t = new Tenant(api);
        var admin = await (await t.As(Guid.CreateVersion7(), SampleRoles.Administrator).GetAsync("/api/meta")).Json();
        Assert.True(admin.GetProperty("settings").GetProperty("canEditTenant").GetBoolean());
        var manager = await (await t.Manager.GetAsync("/api/meta")).Json();
        Assert.False(manager.GetProperty("settings").GetProperty("canEditTenant").GetBoolean());
        var forbidden = await t.Manager.SendAsync(Request(HttpMethod.Put, "/api/settings/tenant", """{"values":{"ui.viewStrategy":"tabs"}}"""));
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.Contains("keel.forbidden.settings", await forbidden.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        await (await t.Manager.DeleteAsync("/api/settings/tenant")).Problem(HttpStatusCode.Forbidden);
    }
}
