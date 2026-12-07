using System.Net.Http.Headers;
using System.Text;
using Keel.AspNetCore.Auth;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace Keel.AspNetCore.Tests;

/// <summary>
/// <c>/api/security/explain|matrix|view-as</c>: response shape, the matrix ETag, the constant 403 for everyone who is not an administrator
/// (whatever they send, the body is never read), view-as request validation, the meta flag and the view-as token format.
/// </summary>
public sealed class SecurityEndpointTests(ApiFixture api)
{
    private static string Explain(string roles, string entity, string op, string? extra = null) =>
        $$"""{"roles":[{{roles}}],"entityId":"{{entity}}","operation":"{{op}}"{{extra}}}""";

    private static List<string> Strings(JsonElement e) => [.. e.EnumerateArray().Select(x => x.GetString()!)];

    [Fact]
    public async Task Explain_ShapeWithMemberSqlAndRls()
    {
        var admin = new Tenant(api).As(Guid.CreateVersion7(), SampleRoles.Administrator);
        var json = await (await admin.PostJson("/api/security/explain",
            Explain("\"Sales\",\"Ghost\"", Product.EntityId, "read", ",\"member\":\"Cost\""))).Json();
        Assert.Equal(["Sales"], Strings(json.GetProperty("roles").GetProperty("known")));
        Assert.Equal(["Ghost"], Strings(json.GetProperty("roles").GetProperty("unknown")));
        Assert.False(json.GetProperty("administrative").GetBoolean());
        Assert.Equal(Product.EntityId, json.GetProperty("entity").GetProperty("id").GetString());
        var decision = json.GetProperty("decision");
        Assert.Equal(("allowed", "typeAllow"), (decision.GetProperty("result").GetString(), decision.GetProperty("code").GetString()));
        var sales = Assert.Single(json.GetProperty("contributions").EnumerateArray());
        Assert.Equal("denyAllByDefault", sales.GetProperty("policy").GetString());
        Assert.Equal(["read", "create", "navigate"], Strings(sales.GetProperty("typeAllow")));
        var rule = Assert.Single(sales.GetProperty("objectRules").EnumerateArray());
        Assert.Equal("currentUserId", rule.GetProperty("criteria").GetProperty("var").GetString());
        var merged = json.GetProperty("merged");
        Assert.True(merged.GetProperty("criteria").GetBoolean());
        Assert.Equal("""SELECT t."id" FROM "inventory"."product" AS t WHERE t."tenant_id" = $1""", merged.GetProperty("sql").GetString());
        var parameter = Assert.Single(merged.GetProperty("parameters").EnumerateArray());
        Assert.Equal(("$1", "guid", "tenant"), (parameter.GetProperty("name").GetString(), parameter.GetProperty("type").GetString(),
            parameter.GetProperty("source").GetString()));
        Assert.Equal("keel_tenant_isolation", json.GetProperty("rls").GetProperty("policy").GetString());
        Assert.Equal(JsonValueKind.Null, json.GetProperty("object").ValueKind);
        var member = json.GetProperty("member");
        Assert.False(member.GetProperty("readable").GetBoolean());
        Assert.Equal(["memberDeny:Sales"], Strings(member.GetProperty("reasons")));
        Assert.Equal("no-store", (await admin.PostJson("/api/security/explain", Explain("\"Sales\"", Product.EntityId, "read"))).Headers.CacheControl!.ToString());
    }

    [Fact]
    public async Task Explain_ObjectProbe_FlagsOnly_ForeignAndMissingAreNotFound()
    {
        var tenant = new Tenant(api);
        var owner = Guid.CreateVersion7();
        var id = await tenant.ProductAsync("probe", owner);
        var admin = tenant.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        var own = await (await admin.PostJson("/api/security/explain",
            Explain("\"Sales\"", Product.EntityId, "write", $",\"userId\":\"{owner}\",\"objectId\":\"{id}\""))).Json();
        var o = own.GetProperty("object");
        Assert.True(o.GetProperty("found").GetBoolean() && o.GetProperty("readable").GetBoolean() && o.GetProperty("writable").GetBoolean());
        Assert.False(o.GetProperty("deletable").GetBoolean());
        Assert.True(Assert.Single(o.GetProperty("rules").EnumerateArray()).GetProperty("matches").GetBoolean());
        Assert.DoesNotContain("probe", own.GetRawText(), StringComparison.Ordinal);   // no member values
        var other = (await (await admin.PostJson("/api/security/explain",
            Explain("\"Sales\"", Product.EntityId, "write", $",\"objectId\":\"{id}\""))).Json()).GetProperty("object");
        Assert.False(other.GetProperty("writable").GetBoolean());
        Assert.False(Assert.Single(other.GetProperty("rules").EnumerateArray()).GetProperty("matches").GetBoolean());
        var foreignAdmin = new Tenant(api).As(Guid.CreateVersion7(), SampleRoles.Administrator);
        foreach (var target in new[] { id, Guid.CreateVersion7() })
        {
            var missing = (await (await foreignAdmin.PostJson("/api/security/explain",
                Explain("\"Sales\"", Product.EntityId, "read", $",\"objectId\":\"{target}\""))).Json()).GetProperty("object");
            Assert.Equal("""{"found":false}""", missing.GetRawText());
        }
    }

    [Theory]
    [InlineData("""{"roles":[],"entityId":"Inventory.Product","operation":"read","extra":1}""")]
    [InlineData("""{"roles":[],"entityId":"Nope.Nope","operation":"read"}""")]
    [InlineData("""{"roles":[],"entityId":"Inventory.Product","operation":"fly"}""")]
    [InlineData("""{"roles":[],"entityId":"Inventory.Product","operation":"execute"}""")]
    [InlineData("""{"roles":[],"entityId":"Inventory.Product","operation":"read","actionId":"Inventory.Product.Activate"}""")]
    [InlineData("""{"roles":[],"entityId":"Inventory.Product","operation":"read","member":"Nope"}""")]
    [InlineData("""{"roles":[],"roles":[],"entityId":"Inventory.Product","operation":"read"}""")]
    [InlineData("""{"roles":[],"entityId":"Telemetry.SensorReading","operation":"read","objectId":"00000000-0000-0000-0000-000000000001"}""")]
    public async Task Explain_StrictBody_400(string body)
    {
        var admin = new Tenant(api).As(Guid.CreateVersion7(), SampleRoles.Administrator);
        await (await admin.PostJson("/api/security/explain", body)).Problem(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Explain_Execute_AddsTheAction()
    {
        var admin = new Tenant(api).As(Guid.CreateVersion7(), SampleRoles.Administrator);
        var json = await (await admin.PostJson("/api/security/explain",
            Explain("\"Sales\"", Product.EntityId, "execute", ",\"actionId\":\"Inventory.Product.AdjustPrice\""))).Json();
        var action = json.GetProperty("action");
        Assert.False(action.GetProperty("allowed").GetBoolean());
        Assert.Equal("actionDenied", action.GetProperty("code").GetString());
        Assert.True(json.GetProperty("contributions")[0].GetProperty("action").GetProperty("denied").GetBoolean());
    }

    /// <summary>Everyone who is not an administrator gets one constant 403, before any input is looked at.</summary>
    [Fact]
    public async Task NonAdministrators_GetOneConstantForbiddenBody()
    {
        var tenant = new Tenant(api);
        var bodies = new List<string>();
        foreach (var role in new[] { SampleRoles.Sales, SampleRoles.Viewer, SampleRoles.Manager })
        {
            var client = tenant.As(Guid.CreateVersion7(), role);
            var requests = new Func<Task<HttpResponseMessage>>[]
            {
                () => client.PostJson("/api/security/explain", Explain("\"Sales\"", Product.EntityId, "read")),
                () => client.PostJson("/api/security/explain", "{garbage"),
                () => client.PostAsync("/api/security/explain", new StringContent(new string('x', 3 << 20), Encoding.UTF8, "text/plain")),
                () => client.PostJson("/api/security/explain", Explain("\"Sales\"", "Nope.Nope", "read")),
                () => client.PostJson("/api/security/explain", Explain("\"Sales\"", Product.EntityId, "read", $",\"objectId\":\"{Guid.CreateVersion7()}\"")),
                () => client.GetAsync("/api/security/matrix?combine=" + new string('x', 500)),
                () => client.PostJson("/api/security/view-as", """{"roles":["Sales"],"reason":"x"}"""),
            };
            foreach (var request in requests) bodies.Add(await ForbiddenBody(await request()));
        }
        Assert.Single(bodies.Distinct());
        Assert.Contains("keel.forbidden.securityTools", bodies[0], StringComparison.Ordinal);
    }

    private static async Task<string> ForbiddenBody(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{(int)response.StatusCode}: {text}");
        using var doc = JsonDocument.Parse(text);
        return string.Join(",", doc.RootElement.EnumerateObject().Where(p => p.Name != "traceId").Select(p => p.ToString()));
    }

    [Fact]
    public async Task ToolsOff_AdministratorsGetTheSameForbiddenBody()
    {
        await using var host = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Testing");
            b.ConfigureAppConfiguration((_, c) => c.AddInMemoryCollection(api.AppSettings)
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Keel:Security:Tools"] = "false" }));
        });
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            KeelDevTokens.Create(api.Auth, Guid.CreateVersion7(), Guid.CreateVersion7(), [SampleRoles.Administrator]));
        var off = await ForbiddenBody(await client.GetAsync("/api/security/matrix"));
        var sales = await ForbiddenBody(await new Tenant(api).As(Guid.CreateVersion7(), SampleRoles.Sales).GetAsync("/api/security/matrix"));
        Assert.Equal(sales, off);
        Assert.False((await (await client.GetAsync("/api/meta")).Json()).TryGetProperty("securityTools", out _));
    }

    [Fact]
    public async Task Matrix_StrongETag_304_AndCombinedRow()
    {
        var admin = new Tenant(api).As(Guid.CreateVersion7(), SampleRoles.Administrator);
        var response = await admin.GetAsync("/api/security/matrix");
        var json = await response.Json();
        Assert.True(response.Headers.CacheControl is { Private: true, NoCache: true });
        var etag = response.Headers.ETag!;
        Assert.False(etag.IsWeak);
        Assert.Contains(SampleRoles.Sales, Strings(json.GetProperty("roles")));
        var sales = json.GetProperty("cells").EnumerateArray().Single(c => c.GetProperty("role").GetString() == "Sales"
            && c.GetProperty("entity").GetString() == Product.EntityId);
        Assert.Equal(["Cost"], Strings(sales.GetProperty("memberDenies")));
        Assert.Equal("criteria", sales.GetProperty("write").GetString());
        Assert.Equal(JsonValueKind.Null, json.GetProperty("combined").ValueKind);
        var again = new HttpRequestMessage(HttpMethod.Get, "/api/security/matrix");
        again.Headers.IfNoneMatch.Add(etag);
        Assert.Equal(HttpStatusCode.NotModified, (await admin.SendAsync(again)).StatusCode);
        var combined = (await (await admin.GetAsync("/api/security/matrix?combine=Viewer,Sales,Ghost")).Json()).GetProperty("combined");
        Assert.Equal(["Sales", "Viewer"], Strings(combined.GetProperty("roles")));
        Assert.Equal(["Ghost"], Strings(combined.GetProperty("unknown")));
        Assert.Equal("deny", combined.GetProperty("cells").EnumerateArray().Single(c => c.GetProperty("entity").GetString() == Product.EntityId)
            .GetProperty("export").GetString());
    }

    [Theory]
    [InlineData("""{"roles":["Sales"]}""")]
    [InlineData("""{"roles":["Sales"],"reason":"   "}""")]
    [InlineData("""{"roles":["Ghost"],"reason":"ticket"}""")]
    [InlineData("""{"roles":[],"reason":"ticket"}""")]
    [InlineData("""{"roles":["Sales"],"reason":"ticket","admin":true}""")]
    public async Task ViewAs_StrictBody_400(string body)
    {
        var admin = new Tenant(api).As(Guid.CreateVersion7(), SampleRoles.Administrator);
        await (await admin.PostJson("/api/security/view-as", body)).Problem(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task ViewAs_IssuesAShortLivedToken_AndMetaAnnouncesTheTools()
    {
        var admin = new Tenant(api).As(Guid.CreateVersion7(), SampleRoles.Administrator);
        var json = await (await admin.PostJson("/api/security/view-as", """{"roles":["Sales"],"reason":"ticket #1"}""")).Json();
        var expires = json.GetProperty("expiresAt").GetDateTimeOffset();
        Assert.InRange(expires - DateTimeOffset.UtcNow, TimeSpan.FromMinutes(29), TimeSpan.FromMinutes(30.5));
        Assert.True(ViewAsToken.TryRead(Encoding.UTF8.GetBytes(ApiFixture.ViewAsKey), json.GetProperty("token").GetString(), out var claims));
        Assert.Equal(["Sales"], claims.Roles);
        Assert.True((await (await admin.GetAsync("/api/meta")).Json()).GetProperty("securityTools").GetProperty("viewAs").GetBoolean());
        Assert.False((await (await new Tenant(api).As(Guid.CreateVersion7(), SampleRoles.Sales).GetAsync("/api/meta")).Json())
            .TryGetProperty("securityTools", out _));
    }

    [Fact]
    public void ViewAsToken_RoundTrip_Tamper_WrongKey_Malformed()
    {
        var key = Encoding.UTF8.GetBytes(ApiFixture.ViewAsKey);
        var claims = new ViewAsClaims(Guid.CreateVersion7(), Guid.CreateVersion7(), ["Sales", "Viewer"], Guid.CreateVersion7(), "ş-user",
            DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds()), Guid.CreateVersion7());
        var token = ViewAsToken.Create(key, claims);
        Assert.True(ViewAsToken.TryRead(key, token, out var read));
        Assert.Equal((claims.Tenant, claims.Admin, claims.UserId, claims.UserName, claims.ExpiresAt, claims.Id),
            (read.Tenant, read.Admin, read.UserId, read.UserName, read.ExpiresAt, read.Id));
        Assert.Equal(claims.Roles, read.Roles);

        var dot = token.IndexOf('.');
        var payload = System.Buffers.Text.Base64Url.DecodeFromChars(token.AsSpan(0, dot));
        var tampered = Encoding.UTF8.GetString(payload).Replace("Viewer", "Admins", StringComparison.Ordinal);
        Assert.False(ViewAsToken.TryRead(key, System.Buffers.Text.Base64Url.EncodeToString(Encoding.UTF8.GetBytes(tampered)) + token[dot..], out _));
        Assert.False(ViewAsToken.TryRead(Encoding.UTF8.GetBytes("another-view-as-key-0123456789abcdef!!"), token, out _));
        Assert.False(ViewAsToken.TryRead(key, token[..^2], out _));
        foreach (var bad in new[] { null, "", ".", "a.b.c", token.Replace('.', '_'), new string('a', ViewAsToken.MaxLength + 1) })
            Assert.False(ViewAsToken.TryRead(key, bad, out _));
    }
}
