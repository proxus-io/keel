using System.Net.Http.Headers;
using System.Text;
using Keel.AspNetCore.Auth;

namespace Keel.AspNetCore.Tests;

/// <summary>
/// /api/me, /api/users* over HTTP with the default role source (<c>token</c>): the directory is filled from tokens only, emails reach
/// user administrators only, role assignments are refused in token mode while deactivation applies at once, and changes are audited.
/// </summary>
public sealed class UserEndpointTests(ApiFixture api)
{
    private HttpClient Named(Tenant t, Guid user, string name, string? email, params string[] roles)
    {
        var client = api.Factory.CreateClient();
        var extra = email is null ? null : new Dictionary<string, string> { ["email"] = email };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            KeelDevTokens.Create(api.Auth, user, t.Id, roles, name, extraClaims: extra));
        return client;
    }

    private static HttpRequestMessage Request(HttpMethod method, string url, string? json = null, string? ifMatch = null)
    {
        var request = new HttpRequestMessage(method, url);
        if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        if (ifMatch is not null) request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        return request;
    }

    private static async Task<string?> Code(HttpResponseMessage response, HttpStatusCode expected)
    {
        var json = await response.Json(expected);
        return json.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    [Fact]
    public async Task Me_DescribesTheCaller_FromTheToken()
    {
        var t = new Tenant(api);
        var id = Guid.CreateVersion7();
        var me = await (await Named(t, id, "Sam Sales", "sam@acme.example", SampleRoles.Sales, "unknown-role").GetAsync("/api/me")).Json();
        Assert.Equal((id, t.Id, "Sam Sales", "sam@acme.example", "token"), (me.GetProperty("id").GetGuid(), me.GetProperty("tenantId").GetGuid(),
            me.GetProperty("name").GetString(), me.GetProperty("email").GetString(), me.GetProperty("roleSource").GetString()));
        var role = Assert.Single(me.GetProperty("roles").EnumerateArray(), r => r.GetProperty("name").GetString() == SampleRoles.Sales);
        Assert.Equal(("token", true, false), (role.GetProperty("source").GetString(), role.GetProperty("known").GetBoolean(),
            role.GetProperty("administrative").GetBoolean()));
        Assert.False(me.GetProperty("canAdminUsers").GetBoolean());
        Assert.False(me.GetProperty("operator").GetBoolean());
        Assert.Equal("no-store", (await Named(t, id, "Sam Sales", null).GetAsync("/api/me")).Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task Administrators_ListAndSearch_WithEmails_LookupNeverShowsEmails()
    {
        var t = new Tenant(api);
        var anna = Guid.CreateVersion7();
        var bert = Guid.CreateVersion7();
        await (await Named(t, anna, "Anna Analyst", "anna@acme.example", SampleRoles.Viewer).GetAsync("/api/me")).Json();
        await (await Named(t, bert, "Bert Buyer", "bert@acme.example", SampleRoles.Sales).GetAsync("/api/me")).Json();
        var admin = Named(t, Guid.CreateVersion7(), "Ada Admin", null, SampleRoles.Administrator);

        var page = await (await admin.GetAsync("/api/users?search=ANNA")).Json();
        Assert.Equal(1, page.GetProperty("total").GetInt64());
        var item = Assert.Single(page.GetProperty("items").EnumerateArray());
        Assert.Equal(("Anna Analyst", "anna@acme.example", true), (item.GetProperty("name").GetString(), item.GetProperty("email").GetString(),
            item.GetProperty("active").GetBoolean()));
        Assert.Equal([SampleRoles.Viewer], item.GetProperty("tokenRoles").EnumerateArray().Select(r => r.GetString()));
        Assert.Equal(1, (await (await admin.GetAsync("/api/users?search=bert@acme")).Json()).GetProperty("total").GetInt64());
        Assert.True((await (await admin.GetAsync("/api/users?take=2")).Json()).GetProperty("total").GetInt64() >= 3);

        // Every user of the tenant may resolve names (no email); search lists active users only.
        var lookup = await (await Named(t, bert, "Bert Buyer", null, SampleRoles.Sales).GetAsync("/api/users/lookup?search=anna")).Json();
        var found = Assert.Single(lookup.GetProperty("items").EnumerateArray());
        Assert.Equal(anna, found.GetProperty("id").GetGuid());
        Assert.False(found.TryGetProperty("email", out _));
        var byIds = await (await t.Manager.GetAsync($"/api/users/lookup?ids={anna},{bert},{Guid.CreateVersion7()}")).Json();
        Assert.Equal(2, byIds.GetProperty("items").GetArrayLength());
        Assert.Equal(HttpStatusCode.BadRequest, (await t.Manager.GetAsync("/api/users/lookup?ids=nope")).StatusCode);

        Assert.Equal("keel.forbidden.users", await Code(await t.Manager.GetAsync("/api/users"), HttpStatusCode.Forbidden));
        Assert.Equal("keel.forbidden.users", await Code(await t.Manager.GetAsync($"/api/users/{anna}"), HttpStatusCode.Forbidden));
    }

    [Fact]
    public async Task TokenMode_RefusesRoleAssignments_ButDeactivationAppliesAtOnce_AndIsAudited()
    {
        var t = new Tenant(api);
        var victim = Guid.CreateVersion7();
        var victimClient = Named(t, victim, "Vic Victim", null, SampleRoles.Viewer);
        await (await victimClient.GetAsync("/api/me")).Json();
        var adminId = Guid.CreateVersion7();
        var admin = Named(t, adminId, "Ada Admin", null, SampleRoles.Administrator);

        var detail = await (await admin.GetAsync($"/api/users/{victim}")).Json();
        Assert.Equal(("token", false, true, "keel.users.roleSource"), (detail.GetProperty("roleSource").GetString(),
            detail.GetProperty("canEdit").GetBoolean(), detail.GetProperty("canChangeStatus").GetBoolean(), detail.GetProperty("editReason").GetString()));
        var version = detail.GetProperty("version").GetInt64();
        Assert.Equal("keel.users.roleSource", await Code(await admin.SendAsync(Request(HttpMethod.Put, $"/api/users/{victim}/roles",
            """{"roles":["Viewer"]}""")), HttpStatusCode.Conflict));

        // Stale If-Match ⇒ 409; then deactivate with a reason: the victim's valid token is refused on the next request.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.SendAsync(Request(HttpMethod.Post, $"/api/users/{victim}/deactivate", null, "\"99\""))).StatusCode);
        var off = await (await admin.SendAsync(Request(HttpMethod.Post, $"/api/users/{victim}/deactivate", """{"reason":"left the company"}""",
            $"\"{version}\""))).Json();
        Assert.False(off.GetProperty("active").GetBoolean());
        Assert.Equal("keel.users.deactivated", await Code(await victimClient.GetAsync("/api/meta"), HttpStatusCode.Forbidden));
        Assert.Equal("keel.users.deactivated", await Code(await victimClient.GetAsync("/api/me"), HttpStatusCode.Forbidden));

        await (await admin.PostAsync($"/api/users/{victim}/activate", null)).Json();
        await (await victimClient.GetAsync("/api/me")).Json();

        var history = await (await admin.GetAsync($"/api/users/{victim}/history")).Json();
        var entries = history.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(2, entries.Count);
        Assert.Equal(("left the company", adminId), (entries[1].GetProperty("reason").GetString(), entries[1].GetProperty("userId").GetGuid()));
        Assert.Equal("""[{"m":"active","o":true,"n":false}]""", entries[1].GetProperty("changes").GetRawText());

        // Nobody deactivates themselves.
        Assert.Equal("keel.users.self", await Code(await admin.PostAsync($"/api/users/{adminId}/deactivate", null), HttpStatusCode.Forbidden));
    }

    [Fact]
    public async Task UnknownUsers_Are404_AndMetaAnnouncesUserAdministration()
    {
        var t = new Tenant(api);
        var admin = t.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/users/{Guid.CreateVersion7()}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/users/not-a-guid")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync($"/api/users/{Guid.CreateVersion7()}/deactivate", null)).StatusCode);
        var meta = await (await admin.GetAsync("/api/meta")).Json();
        Assert.True(meta.GetProperty("users").GetProperty("canAdmin").GetBoolean());
        Assert.False((await (await t.Manager.GetAsync("/api/meta")).Json()).TryGetProperty("users", out _));
        // No operator role configured in this host: the tenant endpoints do not exist for anybody.
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync("/api/tenants")).StatusCode);
    }
}
