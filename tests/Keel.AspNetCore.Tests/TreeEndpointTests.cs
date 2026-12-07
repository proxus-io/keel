namespace Keel.AspNetCore.Tests;

/// <summary>Tree entities over HTTP on the sample host (<see cref="Location"/>): tree levels, $hasChildren, ancestors, the parent picker
/// lookup, moves via PATCH (cycle, depth), tree criteria in the query wire format, and the meta "hierarchy" block.</summary>
public sealed class TreeEndpointTests(ApiFixture api)
{
    private static readonly string L = Location.EntityId;

    private static async Task<Guid> NodeAsync(Tenant t, string name, Guid? parent = null)
    {
        var parentJson = parent is { } p ? $",\"parentId\":\"{p}\"" : "";
        var json = await (await t.Manager.PostJson($"/api/data/{L}", $$$"""{"name":"{{{name}}}","kind":"Site"{{{parentJson}}}}""")).Json(HttpStatusCode.Created);
        return json.GetProperty("Id").GetGuid();
    }

    private static List<string> Names(JsonElement rows) =>
        [.. rows.EnumerateArray().Select(r => r.GetProperty("Name").GetString()!).Order(StringComparer.Ordinal)];

    [Fact]
    public async Task TreeLevels_HasChildren_Ancestors_AndCriteria()
    {
        var t = new Tenant(api);
        var site = await NodeAsync(t, "site");
        var building = await NodeAsync(t, "building", site);
        var zone = await NodeAsync(t, "zone", building);
        await NodeAsync(t, "other");

        var roots = await (await t.Manager.PostJson($"/api/data/{L}/query", """{"tree":{"parent":null},"sort":[{"field":"Name"}]}""")).Json();
        var rows = roots.GetProperty("rows");
        Assert.Equal(["other", "site"], Names(rows));
        Assert.True(rows.EnumerateArray().Single(r => r.GetProperty("Name").GetString() == "site").GetProperty("$hasChildren").GetBoolean());
        Assert.False(rows.EnumerateArray().Single(r => r.GetProperty("Name").GetString() == "other").GetProperty("$hasChildren").GetBoolean());

        var children = await (await t.Manager.PostJson($"/api/data/{L}/query", $$$$"""{"tree":{"parent":"{{{{site}}}}"}}""")).Json();
        Assert.Equal(["building"], Names(children.GetProperty("rows")));

        var ancestors = await (await t.Manager.GetAsync($"/api/data/{L}/{zone}/ancestors")).Json();
        Assert.Equal(["site", "building"], ancestors.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("Name").GetString()));
        await (await t.Manager.GetAsync($"/api/data/{L}/{Guid.CreateVersion7()}/ancestors")).Problem(HttpStatusCode.NotFound);
        var foreign = new Tenant(api);
        await (await foreign.Manager.GetAsync($"/api/data/{L}/{zone}/ancestors")).Problem(HttpStatusCode.NotFound);

        var under = await (await t.Manager.PostJson($"/api/data/{L}/query",
            $$$$"""{"filter":{"op":"isDescendantOf","value":"{{{{site}}}}"}}""")).Json();
        Assert.Equal(["building", "zone"], Names(under.GetProperty("rows")));
        var above = await (await t.Manager.PostJson($"/api/data/{L}/query",
            $$$$"""{"filter":{"op":"isAncestorOf","value":"{{{{zone}}}}","orSelf":true}}""")).Json();
        Assert.Equal(["building", "site", "zone"], Names(above.GetProperty("rows")));
        await (await t.Manager.PostJson($"/api/data/{Product.EntityId}/query",
            $$$$"""{"filter":{"op":"isChildOf","value":"{{{{site}}}}"}}""")).Problem(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task ParentPicker_ExcludesTheSubtree_AndMovesAreChecked()
    {
        var t = new Tenant(api);
        var site = await NodeAsync(t, "site");
        var building = await NodeAsync(t, "building", site);
        var zone = await NodeAsync(t, "zone", building);
        var other = await NodeAsync(t, "other");

        var lookup = await (await t.Manager.GetAsync($"/api/data/{L}/lookup?take=10&excludeSubtree={building}")).Json();
        Assert.Equal(["other", "site"], Names(lookup.GetProperty("items")));
        await (await t.Manager.GetAsync($"/api/data/{L}/lookup?excludeSubtree=nope")).Problem(HttpStatusCode.BadRequest);

        var cycle = await t.Manager.PatchJson($"/api/data/{L}/{building}", $$$$"""{"parentId":"{{{{zone}}}}"}""");
        var problem = await cycle.Json(HttpStatusCode.BadRequest);
        Assert.Equal("keel.tree.cycle", problem.GetProperty("errorCodes").GetProperty("ParentId")[0].GetString());

        await (await t.Manager.PatchJson($"/api/data/{L}/{building}", $$$$"""{"parentId":"{{{{other}}}}"}""")).Json();
        var ancestors = await (await t.Manager.GetAsync($"/api/data/{L}/{zone}/ancestors")).Json();
        Assert.Equal(["other", "building"], ancestors.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("Name").GetString()));
        var underSite = await (await t.Manager.PostJson($"/api/data/{L}/query", $$$$"""{"filter":{"op":"isDescendantOf","value":"{{{{site}}}}"}}""")).Json();
        Assert.Equal(0, underSite.GetProperty("rows").GetArrayLength());
    }

    [Fact]
    public async Task Meta_DescribesTheHierarchy()
    {
        var t = new Tenant(api);
        var meta = await (await t.Manager.GetAsync("/api/meta")).Json();
        var location = meta.GetProperty("entities").EnumerateArray().Single(e => e.GetProperty("id").GetString() == L);
        Assert.Equal("ParentId", location.GetProperty("hierarchy").GetProperty("parent").GetString());
        Assert.Equal(6, location.GetProperty("hierarchy").GetProperty("maxDepth").GetInt32());
        var product = meta.GetProperty("entities").EnumerateArray().Single(e => e.GetProperty("id").GetString() == Product.EntityId);
        Assert.False(product.TryGetProperty("hierarchy", out _));
    }
}
