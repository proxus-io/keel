namespace Keel.AspNetCore.Tests;

/// <summary>Linked data over HTTP on the sample host: <c>GET /api/semantic/context</c> (trimmed per role set, ETag) and
/// <c>Accept: application/ld+json</c> on the object GET (readable members only, tenant-scoped IRIs, 404 like the JSON GET).</summary>
public sealed class SemanticEndpointTests(ApiFixture api)
{
    private static async Task<JsonElement> LdAsync(HttpClient client, string url, string accept = "application/ld+json",
        HttpStatusCode expected = HttpStatusCode.OK, bool expectLd = true)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.ParseAdd(accept);
        var response = await client.SendAsync(request);
        if (expected == HttpStatusCode.OK)
            Assert.Equal(expectLd ? "application/ld+json" : "application/json", response.Content.Headers.ContentType?.MediaType);
        return await response.Json(expected);
    }

    [Fact]
    public async Task Context_IsTrimmedPerRoleSet_AndCachedWithAnETag()
    {
        var t = new Tenant(api);
        var manager = await LdAsync(t.Manager, "/api/semantic/context");
        var managerContext = manager.GetProperty("@context");
        Assert.True(managerContext.GetProperty(Product.EntityId).GetProperty("@context").TryGetProperty("Cost", out _));
        Assert.True(managerContext.TryGetProperty(SensorReading.EntityId, out _));

        var viewer = (await LdAsync(t.As(Guid.CreateVersion7(), SampleRoles.Viewer), "/api/semantic/context")).GetProperty("@context");
        Assert.False(viewer.GetProperty(Product.EntityId).GetProperty("@context").TryGetProperty("Cost", out _));
        Assert.False(viewer.TryGetProperty(SensorReading.EntityId, out _));
        Assert.DoesNotContain("Cost", viewer.GetRawText(), StringComparison.Ordinal);

        var first = await t.Manager.GetAsync("/api/semantic/context");
        var etag = first.Headers.ETag;
        Assert.NotNull(etag);
        using var again = new HttpRequestMessage(HttpMethod.Get, "/api/semantic/context");
        again.Headers.IfNoneMatch.Add(etag);
        Assert.Equal(HttpStatusCode.NotModified, (await t.Manager.SendAsync(again)).StatusCode);
    }

    [Fact]
    public async Task Object_AsJsonLd_HasTenantIris_AndOnlyReadableMembers()
    {
        var t = new Tenant(api);
        var category = await t.CategoryAsync("Pumps");
        var product = await t.ProductAsync("P1", t.ManagerId, category: category);
        var url = $"/api/data/{Product.EntityId}/{product}";

        var ld = await LdAsync(t.Manager, url);
        Assert.Equal($"urn:keel:{t.Id:D}:{Product.EntityId}/{product:D}", ld.GetProperty("@id").GetString());
        Assert.Equal(Product.EntityId, ld.GetProperty("@type").GetString());
        Assert.True(ld.GetProperty("@context").TryGetProperty(Product.EntityId, out _));
        Assert.Equal("P1", ld.GetProperty("Name").GetString());
        Assert.Equal(4m, ld.GetProperty("Cost").GetDecimal());
        Assert.Equal($"urn:keel:{t.Id:D}:{Category.EntityId}/{category:D}", ld.GetProperty("CategoryId").GetProperty("@id").GetString());
        Assert.False(ld.TryGetProperty("Id", out _));
        Assert.False(ld.TryGetProperty("$version", out _));

        var viewer = await LdAsync(t.As(Guid.CreateVersion7(), SampleRoles.Viewer), url);
        Assert.False(viewer.TryGetProperty("Cost", out _));
        Assert.DoesNotContain("\"Cost\"", viewer.GetRawText(), StringComparison.Ordinal);

        // Plain JSON stays the default, also when JSON is preferred explicitly.
        var plain = await (await t.Manager.GetAsync(url)).Json();
        Assert.False(plain.TryGetProperty("@id", out _));
        var preferJson = await LdAsync(t.Manager, url, "application/json, application/ld+json;q=0.5", expectLd: false);
        Assert.False(preferJson.TryGetProperty("@id", out _));

        // Same 404 as the JSON GET: another tenant, an unknown id.
        await LdAsync(new Tenant(api).Manager, url, expected: HttpStatusCode.NotFound);
        await LdAsync(t.Manager, $"/api/data/{Product.EntityId}/{Guid.CreateVersion7()}", expected: HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ContextRequiresAuthentication()
    {
        using var anonymous = api.Factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/semantic/context")).StatusCode);
    }
}
