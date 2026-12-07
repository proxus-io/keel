namespace Keel.AspNetCore.Tests;

/// <summary>Relations in /api/meta (trimmed per role), the graph endpoints over HTTP, view-as, and the MCP graph tools (compact results,
/// listed only when a relation is traversable, keel_describe with relations).</summary>
public sealed class GraphEndpointTests(ApiFixture api)
{
    private static JsonElement Entity(JsonElement meta, string id) =>
        meta.GetProperty("entities").EnumerateArray().Single(e => e.GetProperty("id").GetString() == id);

    private static List<string> Relations(JsonElement entity) => entity.TryGetProperty("relations", out var r)
        ? [.. r.EnumerateArray().Select(x => x.GetProperty("name").GetString() + ":" + x.GetProperty("direction").GetString())]
        : [];

    [Fact]
    public async Task Meta_ListsTraversableRelations_PerRole()
    {
        var manager = await (await api.Client(Guid.CreateVersion7(), Guid.CreateVersion7(), SampleRoles.Manager).GetAsync("/api/meta")).Json();
        var product = Entity(manager, Product.EntityId);
        Assert.Contains("category:out", Relations(product));
        Assert.Contains("tags:out", Relations(product));
        Assert.Contains("movements:in", Relations(product));
        var category = product.GetProperty("relations").EnumerateArray().Single(r => r.GetProperty("name").GetString() == "category");
        Assert.Equal(Category.EntityId, category.GetProperty("entityId").GetString());
        Assert.False(category.GetProperty("many").GetBoolean());
        Assert.Equal(Product.EntityId + ".category", category.GetProperty("relation").GetString());
        var tree = Entity(manager, Location.EntityId).GetProperty("relations").EnumerateArray().Single(r => r.GetProperty("name").GetString() == "children");
        Assert.True(tree.GetProperty("transitive").GetBoolean());
        Assert.True(tree.GetProperty("containment").GetBoolean());
        Assert.Equal(["products:in"], Relations(Entity(manager, Category.EntityId)));

        // SalesRep reads products, categories and tags only: no stock movements, purchase order lines or suppliers in its graph.
        var rep = await (await api.Client(Guid.CreateVersion7(), Guid.CreateVersion7(), SampleRoles.SalesRep).GetAsync("/api/meta")).Json();
        Assert.Equal(["category:out", "tags:out"], Relations(Entity(rep, Product.EntityId)));
    }

    [Fact]
    public async Task Rest_And_Mcp_ReturnTheSameGraph()
    {
        var t = new Tenant(api);
        var category = await t.CategoryAsync("Pumps");
        var p1 = await t.ProductAsync("p1", Guid.CreateVersion7(), category: category);
        var p2 = await t.ProductAsync("p2", Guid.CreateVersion7(), category: category);

        var rest = await (await t.Manager.PostJson("/api/graph/expand", $$"""{"entity":"{{Category.EntityId}}","id":"{{category}}","depth":1}""")).Json();
        Assert.Equal(["Pumps", "p1", "p2"], rest.GetProperty("nodes").EnumerateArray().Select(n => n.GetProperty("label").GetString()));
        Assert.Equal([0, 1, 1], rest.GetProperty("nodes").EnumerateArray().Select(n => n.GetProperty("depth").GetInt32()));
        Assert.False(rest.GetProperty("limitReached").GetBoolean());

        await using var host = McpClient.Host(api, allowWrites: false);
        var mcp = McpClient.For(api, host, t.ManagerId, t.Id, SampleRoles.Manager);
        var tools = await mcp.Tools();
        Assert.Contains(Category.EntityId, McpClient.Enum(tools, "keel_expand", "entity"));
        var data = await mcp.Data("keel_neighbors", $$"""{"entity":"{{Category.EntityId}}","id":"{{category}}"}""");
        Assert.Equal([Category.EntityId, Product.EntityId, Product.EntityId], data.GetProperty("nodes").EnumerateArray().Select(n => n.GetProperty("e").GetString()));
        Assert.All(data.GetProperty("edges").EnumerateArray(), e => Assert.Equal(Product.EntityId + ".category", e.GetProperty("r").GetString()));
        var path = await mcp.Data("keel_path", $$"""{"entity":"{{Product.EntityId}}","id":"{{p1}}","toEntity":"{{Product.EntityId}}","toId":"{{p2}}"}""");
        Assert.True(path.GetProperty("found").GetBoolean());
        Assert.Equal(3, path.GetProperty("nodes").GetArrayLength());
        Assert.Equal(400, (await mcp.Error("keel_expand", $$"""{"entity":"{{Category.EntityId}}","id":"{{category}}","maxNodes":900}""")).GetProperty("status").GetInt32());
        Assert.Equal(400, (await mcp.Error("keel_neighbors", $$"""{"entity":"{{Category.EntityId}}","id":"{{category}}","bogus":1}""")).GetProperty("status").GetInt32());
        Assert.Equal(404, (await mcp.Error("keel_neighbors", $$"""{"entity":"{{Category.EntityId}}","id":"{{Guid.CreateVersion7()}}"}""")).GetProperty("status").GetInt32());
        var describe = await mcp.Data("keel_describe", $$"""{"entity":"{{Product.EntityId}}"}""");
        Assert.Contains(describe.GetProperty("relations").EnumerateArray(), r => r.GetProperty("name").GetString() == "category");

        var operatorTools = McpClient.Names(await McpClient.For(api, host, Guid.CreateVersion7(), t.Id, SampleRoles.TelemetryOperator).Tools());
        Assert.DoesNotContain("keel_neighbors", operatorTools);
        Assert.DoesNotContain("keel_path", operatorTools);
    }
}
