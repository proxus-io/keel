using System.Net.Http.Headers;
using System.Text;

namespace Keel.Integration.Tests;

/// <summary>
/// Tenant branding never crosses tenants: documents, images, ETags and audit rows are per tenant (RLS on both tables plus explicit
/// tenant predicates); a 304 can never hand one tenant's document to another; view-as stays read-only.
/// </summary>
public sealed class BrandingLeakTests(KeelStack stack)
{
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    private static Task<HttpResponseMessage> Put(HttpClient client, string url, string json) =>
        client.PutAsync(url, new StringContent(json, Encoding.UTF8, "application/json"));

    private static Task<HttpResponseMessage> PutImage(HttpClient client, string slot, byte[] bytes)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return client.PutAsync($"/api/branding/assets/{slot}", content);
    }

    private static async Task<(JsonElement Json, string ETag)> GetBranding(HttpClient client, string? ifNoneMatch = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/branding");
        if (ifNoneMatch is not null) request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);
        var response = await client.SendAsync(request);
        var etag = response.Headers.ETag?.Tag ?? "";
        return (await response.Json(), etag);
    }

    [Fact]
    public async Task Documents_AndImages_StayInTheirTenant()
    {
        var a = new Tenant(stack);
        var b = new Tenant(stack);
        var adminA = a.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        var adminB = b.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        await (await Put(adminA, "/api/branding", """{"appName":"Acme","primaryColor":"#123456","theme":"compact"}""")).Json();
        var logo = (await (await PutImage(adminA, "logoLight", Png)).Json()).GetProperty("logoLight").GetProperty("sha256").GetString()!;

        var (seenByB, _) = await GetBranding(adminB);
        Assert.Equal(0, seenByB.GetProperty("version").GetInt64());
        Assert.Equal(JsonValueKind.Null, seenByB.GetProperty("appName").ValueKind);
        Assert.Equal(JsonValueKind.Null, seenByB.GetProperty("logoLight").ValueKind);
        Assert.Equal("Acme", (await GetBranding(a.Manager)).Json.GetProperty("appName").GetString());

        // B cannot read A's image, not even with A's content address.
        Assert.Equal(HttpStatusCode.NotFound, (await b.Manager.GetAsync($"/api/branding/assets/logoLight?v={logo}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await a.Manager.GetAsync($"/api/branding/assets/logoLight?v={logo}")).StatusCode);

        // B's writes and resets never touch A.
        await (await Put(adminB, "/api/branding", """{"appName":"Globex"}""")).Json();
        await (await adminB.DeleteAsync("/api/branding")).Json();
        var (after, _) = await GetBranding(a.Manager);
        Assert.Equal(("Acme", "#123456"), (after.GetProperty("appName").GetString(), after.GetProperty("primaryColor").GetString()));
        Assert.Equal(logo, after.GetProperty("logoLight").GetProperty("sha256").GetString());
    }

    [Fact]
    public async Task ETags_AreTenantBound_EvenForIdenticalDocuments()
    {
        var a = new Tenant(stack);
        var b = new Tenant(stack);
        var (docA, etagA) = await GetBranding(a.Manager);
        var (docB, etagB) = await GetBranding(b.Manager);
        Assert.Equal(docA.GetRawText(), docB.GetRawText()); // both default
        Assert.NotEqual(etagA, etagB);
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/branding");
        request.Headers.TryAddWithoutValidation("If-None-Match", etagA);
        Assert.Equal(HttpStatusCode.OK, (await b.Manager.SendAsync(request)).StatusCode);
        var own = new HttpRequestMessage(HttpMethod.Get, "/api/branding");
        own.Headers.TryAddWithoutValidation("If-None-Match", etagA);
        var response = await a.Manager.SendAsync(own);
        Assert.Equal(HttpStatusCode.NotModified, response.StatusCode);
        Assert.Contains("private", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Audit_IsWrittenInTheWritersTenantOnly()
    {
        var a = new Tenant(stack);
        var b = new Tenant(stack);
        var adminA = a.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        await (await Put(adminA, "/api/branding", """{"primaryColor":"#0b7285"}""")).Json();
        await (await PutImage(adminA, "favicon", Png)).Json();
        var count = await stack.AdminScalarAsync(
            $"SELECT count(*) FROM keel.audit_log WHERE tenant_id = '{a.Id}' AND entity_id = 'Keel.Branding' AND object_id = '{a.Id}'");
        Assert.Equal("2", count);
        Assert.Equal("0", await stack.AdminScalarAsync($"SELECT count(*) FROM keel.audit_log WHERE tenant_id = '{b.Id}'"));
        var changes = await stack.AdminScalarAsync(
            $"SELECT changes FROM keel.audit_log WHERE tenant_id = '{a.Id}' AND entity_id = 'Keel.Branding' ORDER BY at, block_seq LIMIT 1");
        Assert.Contains("\"n\":\"#0b7285\"", changes, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rls_HidesAndProtectsOtherTenantsRows_ForTheAppRole()
    {
        var a = new Tenant(stack);
        var b = new Tenant(stack);
        await (await Put(a.As(Guid.CreateVersion7(), SampleRoles.Administrator), "/api/branding", """{"appName":"Secret"}""")).Json();
        await using var connection = new NpgsqlConnection(stack.AppConnectionString);
        await connection.OpenAsync();
        async Task<long> CountAsync(Guid? tenant)
        {
            await using var command = new NpgsqlCommand(
                "SELECT set_config('app.tenant_id', @t, false); SELECT count(*) FROM keel.tenant_branding WHERE app_name = 'Secret'", connection);
            command.Parameters.AddWithValue("t", tenant?.ToString() ?? "");
            await using var reader = await command.ExecuteReaderAsync();
            await reader.NextResultAsync();
            await reader.ReadAsync();
            return reader.GetInt64(0);
        }
        Assert.Equal(1, await CountAsync(a.Id));
        Assert.Equal(0, await CountAsync(b.Id));
        Assert.Equal(0, await CountAsync(null));
        await using var insert = new NpgsqlCommand(
            $"SELECT set_config('app.tenant_id', '{b.Id}', false); INSERT INTO keel.tenant_branding (tenant_id, updated_by) VALUES ('{a.Id}', '{Guid.Empty}')",
            connection);
        var ex = await Assert.ThrowsAsync<PostgresException>(() => insert.ExecuteNonQueryAsync());
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState); // RLS WITH CHECK
    }

    [Fact]
    public async Task ViewAs_ReadsBrandingAsTheViewedRoles_AndCannotChangeIt()
    {
        var t = new Tenant(stack);
        var admin = t.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        var json = await (await admin.PostJson("/api/security/view-as", """{"roles":["Sales"],"reason":"branding check"}""")).Json();
        var view = stack.Factory.CreateClient();
        view.DefaultRequestHeaders.Authorization = admin.DefaultRequestHeaders.Authorization;
        view.DefaultRequestHeaders.Add("X-Keel-View-As", json.GetProperty("token").GetString());
        Assert.False((await GetBranding(view)).Json.GetProperty("canEdit").GetBoolean());
        foreach (var response in new[]
                 {
                     await Put(view, "/api/branding", """{"appName":"Hijack"}"""),
                     await view.DeleteAsync("/api/branding"),
                     await PutImage(view, "logoDark", Png),
                 })
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Contains("keel.viewAs.readOnly", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
        Assert.Equal(0, (await GetBranding(admin)).Json.GetProperty("version").GetInt64());
    }

    [Fact]
    public async Task NonAdministrators_CannotWrite_AndGetTheSameForbiddenAnswer()
    {
        var t = new Tenant(stack);
        foreach (var client in new[] { t.Manager, t.As(Guid.CreateVersion7(), SampleRoles.Sales), t.As(Guid.CreateVersion7(), SampleRoles.Viewer) })
        {
            foreach (var response in new[]
                     {
                         await Put(client, "/api/branding", """{"appName":"x"}"""),
                         await client.DeleteAsync("/api/branding"),
                         await PutImage(client, "logoLight", Png),
                         await client.DeleteAsync("/api/branding/assets/logoLight"),
                     })
            {
                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
                Assert.Contains("keel.forbidden.branding", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            }
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await stack.Anonymous().GetAsync("/api/branding")).StatusCode);
        Assert.Equal(0, (await GetBranding(t.Manager)).Json.GetProperty("version").GetInt64());
    }
}
