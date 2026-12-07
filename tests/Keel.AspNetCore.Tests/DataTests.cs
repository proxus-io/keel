using System.Text;

namespace Keel.AspNetCore.Tests;

public sealed class DataTests(ApiFixture api)
{
    private static string Url(string entity, Guid? id = null) => $"/api/data/{entity}" + (id is { } g ? "/" + g : "");

    [Fact]
    public async Task Crud_RoundTrip_AsManager()
    {
        var t = new Tenant(api);
        var category = await t.CategoryAsync("Tools");
        var created = await t.Manager.PostJson(Url(Product.EntityId),
            $$$"""{"name":"Drill","sku":"D-1","price":"129.90","cost":80,"stock":5,"status":"Active","categoryId":"{{{category}}}","ownerId":"{{{t.ManagerId}}}","releasedOn":"2026-03-01","attributes":{"color":"red"}}""");
        var json = await created.Json(HttpStatusCode.Created);
        var id = json.GetProperty("Id").GetGuid();
        Assert.Equal(7, id.Version);
        Assert.Equal(Url(Product.EntityId, id), created.Headers.Location!.ToString());
        Assert.Equal(129.90m, json.GetProperty("Price").GetDecimal());
        Assert.Equal("red", json.GetProperty("Attributes").GetProperty("color").GetString());
        Assert.Equal(1, json.GetProperty("Status").GetInt32());
        Assert.Equal("no-store", created.Headers.CacheControl!.ToString());

        var got = await (await t.Manager.GetAsync(Url(Product.EntityId, id))).Json();
        Assert.Equal("Tools", got.GetProperty("Category.Name").GetString());
        Assert.Equal("2026-03-01", got.GetProperty("ReleasedOn").GetString());

        var patched = await (await t.Manager.PatchJson(Url(Product.EntityId, id), """{"stock":7,"categoryId":null}""")).Json();
        Assert.Equal(7, patched.GetProperty("Stock").GetInt32());
        Assert.Equal(JsonValueKind.Null, patched.GetProperty("CategoryId").ValueKind);

        Assert.Equal(HttpStatusCode.NoContent, (await t.Manager.DeleteAsync(Url(Product.EntityId, id))).StatusCode);
        await (await t.Manager.GetAsync(Url(Product.EntityId, id))).Problem(HttpStatusCode.NotFound);
        await (await t.Manager.DeleteAsync(Url(Product.EntityId, id))).Problem(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Query_Rows_Paging_Groups_Lookup()
    {
        var t = new Tenant(api);
        var category = await t.CategoryAsync("Garden");
        for (var i = 0; i < 5; i++) await t.ProductAsync($"P{i}", t.ManagerId, price: 10 + i, category: i % 2 == 0 ? category : null);

        var page1 = await (await t.Manager.PostJson($"{Url(Product.EntityId)}/query", """{"sort":[{"field":"Price","desc":true}],"take":2}""")).Json();
        Assert.Equal(["P4", "P3"], page1.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("Name").GetString()));
        var next = page1.GetProperty("next").GetString()!;
        var page2 = await (await t.Manager.PostJson($"{Url(Product.EntityId)}/query", $$"""{"sort":[{"field":"Price","desc":true}],"take":2,"after":"{{next}}"}""")).Json();
        Assert.Equal(["P2", "P1"], page2.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("Name").GetString()));

        var filtered = await (await t.Manager.PostJson($"{Url(Product.EntityId)}/query",
            """{"filter":{"field":"Category.Name","op":"eq","value":"Garden"},"select":["Name"]}""")).Json();
        Assert.Equal(3, filtered.GetProperty("rows").GetArrayLength());
        Assert.Equal(["Name"], filtered.GetProperty("rows")[0].EnumerateObject().Select(p => p.Name));

        var groups = await (await t.Manager.PostJson($"{Url(Product.EntityId)}/query",
            """{"groupBy":"CategoryId","aggregates":[{"field":"Price","fn":"sum"}]}""")).Json();
        Assert.Equal(2, groups.GetProperty("groups").GetArrayLength());
        Assert.False(groups.GetProperty("truncated").GetBoolean());
        Assert.Equal(60m, groups.GetProperty("groups").EnumerateArray().Sum(g => g.GetProperty("aggregates").GetProperty("Sum(Price)").GetDecimal()));

        var lookup = await (await t.Manager.GetAsync($"{Url(Category.EntityId)}/lookup?search=gar&take=5")).Json();
        Assert.Equal("Garden", lookup.GetProperty("items")[0].GetProperty("Name").GetString());
        await (await t.Manager.GetAsync($"{Url(Category.EntityId)}/lookup?take=abc")).Problem(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task TenantIsolation_EveryEndpoint()
    {
        var a = new Tenant(api);
        var b = new Tenant(api);
        var id = await a.ProductAsync("Secret", a.ManagerId);
        await (await b.Manager.GetAsync(Url(Product.EntityId, id))).Problem(HttpStatusCode.NotFound);
        await (await b.Manager.PatchJson(Url(Product.EntityId, id), """{"stock":1}""")).Problem(HttpStatusCode.NotFound);
        await (await b.Manager.DeleteAsync(Url(Product.EntityId, id))).Problem(HttpStatusCode.NotFound);
        var rows = await (await b.Manager.PostJson($"{Url(Product.EntityId)}/query", "{}")).Json();
        Assert.Equal(0, rows.GetProperty("rows").GetArrayLength());
        var groups = await (await b.Manager.PostJson($"{Url(Product.EntityId)}/query", """{"aggregates":[{"field":"Price","fn":"count"}]}""")).Json();
        Assert.Equal(0, groups.GetProperty("groups")[0].GetProperty("count").GetInt64());
        Assert.Equal(1, (await (await a.Manager.GetAsync(Url(Product.EntityId, id))).Json()).GetProperty("Stock").GetInt32() + 1);
    }

    [Fact]
    public async Task Sales_ObjectAndMemberSecurity()
    {
        var t = new Tenant(api);
        var alice = Guid.CreateVersion7();
        var sales = t.As(alice, SampleRoles.Sales);
        var own = await t.ProductAsync("Mine", alice);
        var foreign = await t.ProductAsync("Theirs", t.ManagerId);

        var got = await (await sales.GetAsync(Url(Product.EntityId, foreign))).Json();   // type-level Read
        Assert.False(got.TryGetProperty("Cost", out _));
        await (await sales.PatchJson(Url(Product.EntityId, foreign), """{"stock":1}""")).Problem(HttpStatusCode.NotFound);
        await (await sales.PatchJson(Url(Product.EntityId, own), """{"stock":3}""")).Json();
        Assert.Contains("outside your write permissions",
            await (await sales.PatchJson(Url(Product.EntityId, own), $$"""{"ownerId":"{{t.ManagerId}}"}""")).Problem(HttpStatusCode.Forbidden));
        await (await sales.DeleteAsync(Url(Product.EntityId, own))).Problem(HttpStatusCode.Forbidden);
        await (await sales.PostJson(Url(Category.EntityId), """{"name":"X"}""")).Problem(HttpStatusCode.Forbidden);
        await (await sales.PostJson($"{Url(Device.EntityId)}/query", "{}")).Problem(HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData("""{"filter":{"field":"#","op":"gt","value":1}}""")]
    [InlineData("""{"sort":[{"field":"#"}]}""")]
    [InlineData("""{"select":["Name","#"]}""")]
    [InlineData("""{"groupBy":"#"}""")]
    [InlineData("""{"aggregates":[{"field":"#","fn":"max"}]}""")]
    public async Task UnknownAndUnreadableFields_AreIndistinguishable(string template)
    {
        var t = new Tenant(api);
        var sales = t.As(Guid.CreateVersion7(), SampleRoles.Sales);
        var url = $"{Url(Product.EntityId)}/query";
        var unreadable = await (await sales.PostJson(url, template.Replace("#", "Cost"))).Problem(HttpStatusCode.BadRequest);
        var unknown = await (await sales.PostJson(url, template.Replace("#", "Bogus"))).Problem(HttpStatusCode.BadRequest);
        Assert.Equal("Unknown or inaccessible field 'Cost'.", unreadable);
        Assert.Equal("Unknown or inaccessible field 'Bogus'.", unknown);
    }

    [Fact]
    public async Task HttpErrors_AreProblemDetails()
    {
        var t = new Tenant(api);
        var m = t.Manager;
        await (await m.GetAsync("/api/data/Nope.Entity/" + Guid.NewGuid())).Problem(HttpStatusCode.NotFound);
        await (await m.GetAsync(Url(Product.EntityId) + "/not-a-guid")).Problem(HttpStatusCode.NotFound);
        await (await m.PostJson($"{Url(Product.EntityId)}/query", "{not json")).Problem(HttpStatusCode.BadRequest);
        await (await m.PostJson($"{Url(Product.EntityId)}/query", """{"take":1,"bogus":true}""")).Problem(HttpStatusCode.BadRequest);
        await (await m.PostAsync($"{Url(Product.EntityId)}/query", new StringContent("{}", Encoding.UTF8, "text/plain"))).Problem(HttpStatusCode.UnsupportedMediaType);
        var huge = "{\"filter\":{\"field\":\"Name\",\"op\":\"eq\",\"value\":\"" + new string('x', 1_100_000) + "\"}}";
        await (await m.PostJson($"{Url(Product.EntityId)}/query", huge)).Problem(HttpStatusCode.RequestEntityTooLarge);
        await (await m.PostJson(Url(Product.EntityId), """{"sku":"y"}""")).Problem(HttpStatusCode.BadRequest); // name required (ownerId: OnCreated default)
        await (await m.PostJson(Url(SensorReading.EntityId), "{}")).Problem(HttpStatusCode.BadRequest);
        await (await m.DeleteAsync(Url(SensorReading.EntityId, Guid.NewGuid()))).Problem(HttpStatusCode.BadRequest);
    }
}
