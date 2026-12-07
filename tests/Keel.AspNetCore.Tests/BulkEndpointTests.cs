namespace Keel.AspNetCore.Tests;

/// <summary>Bulk edit / delete on the sample host: request shape, dry run, unchanged rows, "all matching the filter", meta flags.</summary>
public sealed class BulkEndpointTests(ApiFixture api)
{
    private static readonly string P = Product.EntityId;
    private static readonly string Url = $"/api/data/{P}/bulk";

    private static string Ids(params Guid[] ids) => "[" + string.Join(',', ids.Select(i => $"\"{i}\"")) + "]";

    [Theory]
    [InlineData("""{"set":{"stock":1}}""")] // no selection
    [InlineData("""{"ids":[],"set":{"stock":1}}""")] // empty selection
    [InlineData("""{"ids":["{ID}"],"all":true,"set":{"stock":1}}""")] // two selections
    [InlineData("""{"ids":["{ID}"]}""")] // neither set nor delete
    [InlineData("""{"ids":["{ID}"],"set":{"stock":1},"delete":true}""")] // both
    [InlineData("""{"ids":["{ID}"],"set":{}}""")] // nothing to set
    [InlineData("""{"ids":["{ID}"],"filter":{"field":"Stock","op":"gt","value":1},"set":{"stock":1}}""")] // filter without all
    [InlineData("""{"ids":["{ID}"],"set":{"stock":1},"mode":"sometimes"}""")]
    [InlineData("""{"ids":["{ID}"],"set":{"stock":1},"extra":1}""")]
    [InlineData("""{"ids":["not-a-guid"],"set":{"stock":1}}""")]
    [InlineData("""{"ids":["{ID}"],"set":{"nope":1}}""")]
    [InlineData("""{"ids":["{ID}"],"set":{"stock":1},"reason":"x\uD800"}""")]
    [InlineData("""{"items":[{"id":"{ID}","version":1.5}],"set":{"stock":1}}""")]
    [InlineData("""{"items":[{"version":"1"}],"set":{"stock":1}}""")]
    public async Task MalformedRequests_Are400(string body)
    {
        var t = new Tenant(api);
        var p = await t.ProductAsync("A", t.ManagerId);
        var response = await t.Manager.PostJson(Url, body.Replace("{ID}", p.ToString(), StringComparison.Ordinal));
        await response.Problem(HttpStatusCode.BadRequest);
        Assert.Equal(0, (await (await t.Manager.GetAsync($"/api/data/{P}/{p}")).Json()).GetProperty("Stock").GetInt32());
    }

    [Fact]
    public async Task DryRun_ChangesNothing_UnchangedRowsAreNotWritten_DuplicatesCountOnce()
    {
        var t = new Tenant(api);
        var a = await t.ProductAsync("A", t.ManagerId);
        var b = await t.ProductAsync("B", t.ManagerId);
        await (await t.Manager.PatchJson($"/api/data/{P}/{b}", """{"stock":5}""")).Json();
        var version = (await (await t.Manager.GetAsync($"/api/data/{P}/{b}")).Json()).GetProperty("$version").GetString();

        var preview = await (await t.Manager.PostJson(Url, $$$"""{"ids":{{{Ids(a, b, a)}}},"set":{"stock":5},"dryRun":true}""")).Json();
        Assert.Equal("preview", preview.GetProperty("status").GetString());
        Assert.Equal(2, preview.GetProperty("total").GetInt32());
        Assert.Equal(1, preview.GetProperty("updated").GetInt32());
        Assert.Equal(1, preview.GetProperty("unchanged").GetInt32());
        Assert.Equal(0, (await (await t.Manager.GetAsync($"/api/data/{P}/{a}")).Json()).GetProperty("Stock").GetInt32());

        var done = await (await t.Manager.PostJson(Url, $$$"""{"ids":{{{Ids(a, b)}}},"set":{"stock":5}}""")).Json();
        Assert.Equal("committed", done.GetProperty("status").GetString());
        Assert.Empty(done.GetProperty("rows").EnumerateArray());
        Assert.Equal(5, (await (await t.Manager.GetAsync($"/api/data/{P}/{a}")).Json()).GetProperty("Stock").GetInt32());
        Assert.Equal(version, (await (await t.Manager.GetAsync($"/api/data/{P}/{b}")).Json()).GetProperty("$version").GetString());
    }

    [Fact]
    public async Task AllMatchingTheFilter_ClearsAMember_AndMetaOffersBulk()
    {
        var t = new Tenant(api);
        var a = await t.ProductAsync("Keep", t.ManagerId);
        var b = await t.ProductAsync("Clear", t.ManagerId);
        foreach (var id in new[] { a, b }) await (await t.Manager.PatchJson($"/api/data/{P}/{id}", """{"releasedOn":"2026-01-02"}""")).Json();
        var result = await (await t.Manager.PostJson(Url, """{"all":true,"filter":{"field":"Name","op":"eq","value":"Clear"},"set":{"releasedOn":null}}""")).Json();
        Assert.Equal(1, result.GetProperty("total").GetInt32());
        Assert.Equal(JsonValueKind.Null, (await (await t.Manager.GetAsync($"/api/data/{P}/{b}")).Json()).GetProperty("ReleasedOn").ValueKind);
        Assert.Equal("2026-01-02", (await (await t.Manager.GetAsync($"/api/data/{P}/{a}")).Json()).GetProperty("ReleasedOn").GetString());

        var meta = await (await t.Manager.GetAsync("/api/meta")).Json();
        var product = meta.GetProperty("entities").EnumerateArray().Single(e => e.GetProperty("id").GetString() == P);
        Assert.True(product.GetProperty("operations").GetProperty("bulkEdit").GetBoolean());
        Assert.True(product.GetProperty("operations").GetProperty("bulkDelete").GetBoolean());
        var viewer = await (await t.As(Guid.CreateVersion7(), SampleRoles.Viewer).GetAsync("/api/meta")).Json();
        Assert.False(viewer.GetProperty("entities").EnumerateArray().Single(e => e.GetProperty("id").GetString() == P)
            .GetProperty("operations").GetProperty("bulkEdit").GetBoolean());
    }
}
