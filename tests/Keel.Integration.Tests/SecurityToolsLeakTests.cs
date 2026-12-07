using System.Text;
using Keel.AspNetCore.Auth;
using Keel.AspNetCore.Live;
using Keel.Data.Postgres;
using Keel.TestSupport;
using Microsoft.Extensions.DependencyInjection;

namespace Keel.Integration.Tests;

/// <summary>
/// Leak tests of the security tools (design 5c §6): not an oracle for non-administrators (one constant 403, input never read), tenant
/// binding of the object probe, no runtime values in an explanation, and the audited read-only "view as" (token binding to admin and
/// tenant, expiry, tampering, the operation allowlist, byte-identical reads, one hash-chained audit row, Sales-filtered live events).
/// </summary>
public sealed class SecurityToolsLeakTests(KeelStack stack)
{
    private static readonly byte[] Key = Encoding.UTF8.GetBytes(KeelStack.ViewAsKey);

    private static string Explain(string roles, string entity, string op, string? extra = null) =>
        $$"""{"roles":[{{roles}}],"entityId":"{{entity}}","operation":"{{op}}"{{extra}}}""";

    private static async Task<string> ProblemBody(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.Forbidden)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
        using var doc = JsonDocument.Parse(text);
        return string.Join(",", doc.RootElement.EnumerateObject().Where(p => p.Name != "traceId").Select(p => p.ToString()));
    }

    private static async Task<string> Code(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.Forbidden)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.GetProperty("code").GetString()!;
    }

    private async Task<Guid> FirstProductAsync(HttpClient client) =>
        (await client.AllRows(Product.EntityId)).First().GetProperty("Id").GetGuid();

    [Fact]
    public async Task NotAnOracle_SalesAndViewerGetByteIdenticalForbiddenBodies()
    {
        var foreign = await FirstProductAsync(stack.Bob);   // tenant B
        var bodies = new List<string>();
        foreach (var client in new[] { stack.Alice, stack.Victor, stack.Tina })
        {
            bodies.Add(await ProblemBody(await client.PostJson("/api/security/explain", Explain("\"Sales\"", Product.EntityId, "read"))));
            bodies.Add(await ProblemBody(await client.PostJson("/api/security/explain", "][ not json")));
            bodies.Add(await ProblemBody(await client.PostJson("/api/security/explain", Explain("\"Sales\"", "No.Such", "read"))));
            bodies.Add(await ProblemBody(await client.PostJson("/api/security/explain",
                Explain("\"Sales\"", Product.EntityId, "read", $",\"objectId\":\"{foreign}\""))));
            bodies.Add(await ProblemBody(await client.GetAsync("/api/security/matrix")));
            bodies.Add(await ProblemBody(await client.PostJson("/api/security/view-as", """{"roles":["Administrator"],"reason":"x"}""")));
        }
        Assert.Single(bodies.Distinct());
    }

    [Fact]
    public async Task ObjectProbe_IsTenantBound_ForeignIdEqualsRandomId()
    {
        var foreign = await FirstProductAsync(stack.Bob);
        var own = await FirstProductAsync(stack.Admin);
        string Body(Guid id) => Explain("\"Sales\"", Product.EntityId, "read", $",\"objectId\":\"{id}\"");
        var foreignObject = (await (await stack.Admin.PostJson("/api/security/explain", Body(foreign))).Json()).GetProperty("object").GetRawText();
        var randomObject = (await (await stack.Admin.PostJson("/api/security/explain", Body(Guid.NewGuid()))).Json()).GetProperty("object").GetRawText();
        Assert.Equal("""{"found":false}""", foreignObject);
        Assert.Equal(randomObject, foreignObject);
        var ownObject = (await (await stack.Admin.PostJson("/api/security/explain", Body(own))).Json()).GetProperty("object");
        Assert.True(ownObject.GetProperty("found").GetBoolean());
    }

    [Fact]
    public async Task Explanation_CarriesNoRuntimeValues()
    {
        var alices = (await stack.Alice.AllRows(Product.EntityId)).Select(r => r.GetProperty("Id").GetGuid()).First();
        foreach (var op in new[] { "read", "write", "delete" })
        {
            var text = await (await stack.Admin.PostJson("/api/security/explain",
                Explain("\"Sales\",\"SalesRep\",\"Viewer\"", Product.EntityId, op, $",\"userId\":\"{DemoTenants.Alice}\",\"objectId\":\"{alices}\""))).Content.ReadAsStringAsync();
            foreach (var secret in new[] { DemoTenants.TenantA, DemoTenants.Alice, DemoTenants.Admin, alices })
                Assert.DoesNotContain(secret.ToString(), text, StringComparison.OrdinalIgnoreCase);
            if (op == "write") Assert.Contains("variable:currentUserId", text, StringComparison.Ordinal);
        }
    }

    // ----------------------------------------------------------------- view as

    private sealed record ViewAs(string Token, Guid Id);

    private static async Task<ViewAs> StartAsync(HttpClient admin, string roles, Guid? user = null, string reason = "ticket #123")
    {
        var userJson = user is { } u ? $",\"userId\":\"{u}\"" : "";
        var json = await (await admin.PostJson("/api/security/view-as", $$"""{"roles":[{{roles}}]{{userJson}},"reason":"{{reason}}"}""")).Json();
        var token = json.GetProperty("token").GetString()!;
        Assert.True(ViewAsToken.TryRead(Key, token, out var claims));
        return new ViewAs(token, claims.Id);
    }

    private HttpClient Under(HttpClient client, string token)
    {
        var copy = stack.Factory.CreateClient();
        copy.DefaultRequestHeaders.Authorization = client.DefaultRequestHeaders.Authorization;
        copy.DefaultRequestHeaders.Add("X-Keel-View-As", token);
        return copy;
    }

    [Fact]
    public async Task ViewAs_TokenIsBoundToAdminTenantAndTime_AndCannotBeTampered()
    {
        var t = new Tenant(stack);
        var adminId = Guid.CreateVersion7();
        var admin = t.As(adminId, SampleRoles.Administrator);
        var salesUser = Guid.CreateVersion7();
        var product = await t.ProductAsync("bound", salesUser);
        var view = await StartAsync(admin, "\"Sales\"", salesUser);
        var url = Http.DataUrl(Product.EntityId, product);
        Assert.Equal(HttpStatusCode.OK, (await Under(admin, view.Token).GetAsync(url)).StatusCode);

        var invalid = new List<HttpResponseMessage>
        {
            await Under(t.As(salesUser, SampleRoles.Sales), view.Token).GetAsync(url),                 // stolen by a non-admin
            await Under(t.As(Guid.CreateVersion7(), SampleRoles.Administrator), view.Token).GetAsync(url), // another admin, same tenant
            await Under(new Tenant(stack).As(adminId, SampleRoles.Administrator), view.Token).GetAsync(url), // same admin id, other tenant
            await Under(t.As(adminId, SampleRoles.Manager), view.Token).GetAsync(url),                  // no longer administrative
        };
        var expired = ViewAsToken.Create(Key, new ViewAsClaims(t.Id, adminId, [SampleRoles.Sales], salesUser, null,
            DateTimeOffset.UtcNow.AddSeconds(-5), Guid.CreateVersion7()));
        invalid.Add(await Under(admin, expired).GetAsync(url));
        var dot = view.Token.IndexOf('.');
        var payload = Encoding.UTF8.GetString(System.Buffers.Text.Base64Url.DecodeFromChars(view.Token.AsSpan(0, dot)));
        var tampered = System.Buffers.Text.Base64Url.EncodeToString(Encoding.UTF8.GetBytes(payload.Replace("\"Sales\"", "\"Manager\"", StringComparison.Ordinal)))
            + view.Token[dot..];
        invalid.Add(await Under(admin, tampered).GetAsync(url));
        invalid.Add(await Under(admin, "garbage").GetAsync(url));
        var bodies = new List<string>();
        foreach (var response in invalid)
        {
            var body = await ProblemBody(response);
            Assert.Contains("keel.viewAs.invalid", body, StringComparison.Ordinal);
            bodies.Add(body);
        }
        Assert.Single(bodies.Distinct());
    }

    [Fact]
    public async Task ViewAs_IsReadOnly_EverythingElseIs403_AndNothingChanges()
    {
        var t = new Tenant(stack);
        var admin = t.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        var salesUser = Guid.CreateVersion7();
        var product = await t.ProductAsync("frozen", salesUser);
        var before = await t.GetAsync(Product.EntityId, product);
        var view = Under(admin, (await StartAsync(admin, "\"Sales\"", salesUser)).Token);
        var url = Http.DataUrl(Product.EntityId, product);
        var forbidden = new Func<Task<HttpResponseMessage>>[]
        {
            () => view.PatchJson(url, """{"name":"changed"}"""),
            () => view.PostJson(Http.DataUrl(Product.EntityId), $$"""{"name":"new","sku":"new-sku","ownerId":"{{salesUser}}"}"""),
            () => view.DeleteAsync(url),
            () => view.PostJson("/api/actions/Inventory.Product.Activate", $$"""{"ids":["{{product}}"]}"""),
            () => view.PostJson($"/api/data/{Product.EntityId}/export?format=csv", "{}"),
            () => view.GetAsync($"/api/data/{Product.EntityId}/new"),
            () => view.GetAsync("/api/views/Inventory.Product.ListView/variants"),
            () => view.PostJson("/api/views/Inventory.Product.ListView/variants", """{"name":"v","state":{"v":1}}"""),
            () => view.GetAsync("/api/views/Inventory.Product.ListView/layers/user"),
            () => view.PostJson($"/api/data/{Product.EntityId}/{product}/collections/Tags/link", $$"""{"ids":["{{Guid.NewGuid()}}"]}"""),
            () => view.PostJson("/api/security/explain", Explain("\"Sales\"", Product.EntityId, "read")),
            () => view.GetAsync("/api/security/matrix"),
            () => view.PostJson("/api/security/view-as", """{"roles":["Manager"],"reason":"escalate"}"""),
        };
        foreach (var request in forbidden) Assert.Equal("keel.viewAs.readOnly", await Code(await request()));
        Assert.Equal(before.GetRawText(), (await t.GetAsync(Product.EntityId, product)).GetRawText());
    }

    [Fact]
    public async Task ViewAs_ReadsAreByteIdenticalToTheRealRole()
    {
        var t = new Tenant(stack);
        var admin = t.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        var salesUser = Guid.CreateVersion7();
        var mine = await t.ProductAsync("mine", salesUser, cost: 7m);
        await t.ProductAsync("theirs", Guid.CreateVersion7(), cost: 9m);
        var real = t.As(salesUser, SampleRoles.Sales);
        var view = Under(admin, (await StartAsync(admin, "\"Sales\"", salesUser)).Token);
        foreach (var (method, url, body) in new[]
                 {
                     ("GET", Http.DataUrl(Product.EntityId, mine), (string?)null),
                     ("POST", Http.QueryUrl(Product.EntityId), "{}"),
                     ("GET", Http.LookupUrl(Product.EntityId), null),
                     ("GET", "/api/meta", null),
                 })
        {
            async Task<string> Read(HttpClient c) => await (await (method == "GET" ? c.GetAsync(url) : c.PostJson(url, body!))).Json() is var j
                ? j.GetRawText() : "";
            var expected = await Read(real);
            Assert.Equal(expected, await Read(view));
            if (url != "/api/meta") Assert.DoesNotContain("\"Cost\"", expected, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task ViewAs_Start_WritesOneHashChainedAuditRow_WithTheReason()
    {
        var t = new Tenant(stack);
        var admin = t.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        await t.ProductAsync("audited", Guid.CreateVersion7());   // some ordinary audit rows first
        var view = await StartAsync(admin, "\"Sales\",\"Viewer\"", reason: "ticket #123 ş");
        Assert.Equal("1", await stack.AdminScalarAsync(
            $"SELECT count(*) FROM keel.audit_log WHERE tenant_id = '{t.Id}' AND entity_id = 'Keel.Security' AND object_id = '{view.Id}'"));
        Assert.Equal("ticket #123 ş", await stack.AdminScalarAsync($"SELECT reason FROM keel.audit_log WHERE object_id = '{view.Id}'"));
        var changes = await stack.AdminScalarAsync($"SELECT changes FROM keel.audit_log WHERE object_id = '{view.Id}'");
        Assert.Contains("$viewAs", changes, StringComparison.Ordinal);
        Assert.Contains("Viewer", changes, StringComparison.Ordinal);
        await using var dataSource = NpgsqlDataSource.Create(stack.AdminConnectionString);
        var verified = await AuditVerifier.VerifyAsync(dataSource, t.Id, appRole: false);
        Assert.True(verified.Ok, verified.Problem);
        // Reads under view-as are not audited.
        var under = Under(admin, view.Token);
        await under.PostJson(Http.QueryUrl(Product.EntityId), "{}");
        Assert.Equal("1", await stack.AdminScalarAsync($"SELECT count(*) FROM keel.audit_log WHERE tenant_id = '{t.Id}' AND entity_id = 'Keel.Security'"));
    }

    [Fact]
    public async Task ViewAs_LiveEvents_AreFilteredForTheViewedRoles()
    {
        var t = new Tenant(stack);
        var admin = t.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        await stack.Factory.Services.GetRequiredService<LiveListener>().Listening.WaitAsync(TimeSpan.FromSeconds(30));
        await using var witness = await SseStream.OpenAsync(t.Manager);
        await using var asSales = await SseStream.OpenAsync(Under(admin, (await StartAsync(admin, "\"Sales\"")).Token));
        await using var asTelemetry = await SseStream.OpenAsync(Under(admin, (await StartAsync(admin, "\"TelemetryOperator\"")).Token));
        foreach (var s in new[] { witness, asSales, asTelemetry })
        {
            Assert.Equal(HttpStatusCode.OK, s.Response.StatusCode);
            Assert.Equal("hello", (await s.NextAsync())?.Event);
        }
        var product = await t.ProductAsync("live", Guid.CreateVersion7());
        Assert.NotNull(await witness.NextAsync("change", TimeSpan.FromSeconds(15)));
        Assert.Contains(product.ToString(), (await asSales.NextAsync("change", TimeSpan.FromSeconds(15)))!.Data, StringComparison.Ordinal);
        Assert.Null(await asTelemetry.NextAsync("change", TimeSpan.FromMilliseconds(800)));
    }
}
