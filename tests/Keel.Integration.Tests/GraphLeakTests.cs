using static Keel.Integration.Tests.Http;

namespace Keel.Integration.Tests;

/// <summary>
/// The knowledge-graph endpoints (<c>/api/graph/neighbors|expand|path</c>) under restricted roles: an object the caller cannot read is
/// absent and never traversed through (nothing reachable only through it leaks), hidden reference members make their relation
/// untraversable, link targets are filtered per object, trees are walked strictly, truncation counts only readable neighbors, and tenants
/// never see each other's objects.
/// </summary>
public sealed class GraphLeakTests(KeelStack stack)
{
    private static string Body(string entity, Guid id, string extra = "") => $$"""{"entity":"{{entity}}","id":"{{id}}"{{extra}}}""";

    private static Task<HttpResponseMessage> Graph(HttpClient client, string op, string body) => client.PostJson("/api/graph/" + op, body);

    private static HashSet<Guid> NodeIds(JsonElement result) =>
        [.. result.GetProperty("nodes").EnumerateArray().Select(n => n.GetProperty("id").GetGuid())];

    private static async Task<Guid> CreateAsync(HttpClient client, string entity, string json) =>
        (await (await client.PostJson(DataUrl(entity), json)).Json(HttpStatusCode.Created)).GetProperty("Id").GetGuid();

    private static Task LinkAsync(HttpClient client, Guid product, params Guid[] tags) =>
        client.PostJson($"{DataUrl(Product.EntityId, product)}/collections/Tags/link",
            $$"""{"ids":[{{string.Join(",", tags.Select(t => $"\"{t}\""))}}]}""").ContinueWith(r => r.Result.Json());

    [Fact]
    public async Task OwnProducts_SeeOnlyTheirProducts_AndCountsAreReadableOnly()
    {
        var t = new Tenant(stack);
        var me = Guid.CreateVersion7();
        var category = await t.CategoryAsync("Tools");
        var mine = await t.ProductAsync("mine", me, category: category);
        var theirs = await t.ProductAsync("theirs", Guid.CreateVersion7(), category: category);
        var theirs2 = await t.ProductAsync("theirs2", Guid.CreateVersion7(), category: category);

        var manager = await (await Graph(t.Manager, "neighbors", Body(Category.EntityId, category))).Json();
        Assert.Equal(new[] { category, mine, theirs, theirs2 }.Order(), NodeIds(manager).Order());
        Assert.All(manager.GetProperty("edges").EnumerateArray(), e =>
        {
            Assert.Equal(Product.EntityId + ".category", e.GetProperty("relation").GetString());
            Assert.Equal(category, e.GetProperty("to").GetGuid());
        });
        var truncated = await (await Graph(t.Manager, "neighbors", Body(Category.EntityId, category, ",\"limit\":1"))).Json();
        Assert.Equal(2, truncated.GetProperty("nodes").GetArrayLength());
        var cut = truncated.GetProperty("truncated")[0];
        Assert.Equal("products", cut.GetProperty("relation").GetString());
        Assert.Equal(2, cut.GetProperty("omitted").GetInt64());

        var own = t.As(me, TestRoles.OwnProducts);
        var result = await (await Graph(own, "neighbors", Body(Category.EntityId, category, ",\"limit\":1"))).Json();
        Assert.Equal(new[] { category, mine }.Order(), NodeIds(result).Order());
        Assert.Empty(result.GetProperty("truncated").EnumerateArray()); // the hidden products are not even counted
        var raw = await (await Graph(own, "expand", Body(Category.EntityId, category, ",\"depth\":4"))).Content.ReadAsStringAsync();
        Assert.DoesNotContain(theirs.ToString(), raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("theirs", raw, StringComparison.Ordinal);

        // A hidden seed is the same 404 as a missing one; another tenant's objects too.
        var hidden = await (await Graph(own, "neighbors", Body(Product.EntityId, theirs))).Problem(HttpStatusCode.NotFound);
        Assert.Equal(hidden, await (await Graph(own, "neighbors", Body(Product.EntityId, Guid.CreateVersion7()))).Problem(HttpStatusCode.NotFound));
        var other = new Tenant(stack);
        Assert.Equal(hidden, await (await Graph(other.Manager, "neighbors", Body(Product.EntityId, mine))).Problem(HttpStatusCode.NotFound));
        var path = await Graph(own, "path", Body(Product.EntityId, mine, $",\"toEntity\":\"{Product.EntityId}\",\"toId\":\"{theirs}\""));
        Assert.Equal(hidden, await path.Problem(HttpStatusCode.NotFound));
    }

    [Fact]
    public async Task UnreadableReference_IsNotARelation()
    {
        var t = new Tenant(stack);
        var category = await t.CategoryAsync("Hidden");
        var product = await t.ProductAsync("p", Guid.CreateVersion7(), category: category);
        var blind = t.As(Guid.CreateVersion7(), TestRoles.CategoryBlind);

        var result = await (await Graph(blind, "neighbors", Body(Product.EntityId, product))).Json();
        Assert.Equal([product], NodeIds(result));
        await (await Graph(blind, "neighbors", Body(Product.EntityId, product, ",\"relations\":[\"category\"]"))).Problem(HttpStatusCode.BadRequest);
        var meta = await (await blind.GetAsync("/api/meta")).Content.ReadAsStringAsync();
        Assert.DoesNotContain(Product.EntityId + ".category", meta, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LinkTargets_AreFilteredPerObject_AndPathsDoNotCrossHiddenNodes()
    {
        var t = new Tenant(stack);
        var green = await CreateAsync(t.Manager, Tag.EntityId, """{"name":"Eco","color":"green"}""");
        var red = await CreateAsync(t.Manager, Tag.EntityId, """{"name":"Hot","color":"red"}""");
        var a = await t.ProductAsync("a", Guid.CreateVersion7());
        var b = await t.ProductAsync("b", Guid.CreateVersion7());
        var c = await t.ProductAsync("c", Guid.CreateVersion7());
        await LinkAsync(t.Manager, a, green, red);
        await LinkAsync(t.Manager, b, red);
        await LinkAsync(t.Manager, c, green);

        string To(Guid id) => $",\"toEntity\":\"{Product.EntityId}\",\"toId\":\"{id}\"";
        var found = await (await Graph(t.Manager, "path", Body(Product.EntityId, a, To(b)))).Json();
        Assert.True(found.GetProperty("found").GetBoolean());
        Assert.Equal([a, red, b], found.GetProperty("nodes").EnumerateArray().Select(n => n.GetProperty("id").GetGuid()));
        Assert.Equal(2, found.GetProperty("edges").GetArrayLength());

        var user = t.As(Guid.CreateVersion7(), TestRoles.GreenTags);
        var neighbors = await (await Graph(user, "neighbors", Body(Product.EntityId, a))).Json();
        Assert.Equal(new[] { a, green }.Order(), NodeIds(neighbors).Order());
        // b is readable, but the only connection goes through the hidden red tag: no path, and the red tag never appears.
        var response = await Graph(user, "path", Body(Product.EntityId, a, To(b)));
        var raw = await response.Content.ReadAsStringAsync();
        Assert.False((await response.Json()).GetProperty("found").GetBoolean());
        Assert.DoesNotContain(red.ToString(), raw, StringComparison.OrdinalIgnoreCase);
        var viaGreen = await (await Graph(user, "path", Body(Product.EntityId, a, To(c)))).Json();
        Assert.Equal([a, green, c], viaGreen.GetProperty("nodes").EnumerateArray().Select(n => n.GetProperty("id").GetGuid()));
        var expand = await (await Graph(user, "expand", Body(Product.EntityId, a, ",\"depth\":4"))).Content.ReadAsStringAsync();
        Assert.DoesNotContain(red.ToString(), expand, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(b.ToString(), expand, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Trees_AreWalkedStrictly()
    {
        var t = new Tenant(stack);
        var user = Guid.CreateVersion7();
        var ids = new Dictionary<string, Guid>();
        async Task Add(string name, string? parent, Guid? manager = null)
        {
            var parentJson = parent is null ? "" : $",\"parentId\":\"{ids[parent]}\"";
            var managerJson = manager is { } m ? $",\"managerId\":\"{m}\"" : "";
            ids[name] = await CreateAsync(t.Manager, Location.EntityId, "{\"name\":\"" + name + "\",\"kind\":\"Site\"" + parentJson + managerJson + "}");
        }
        await Add("site", null);
        await Add("bldgA", "site", user);
        await Add("zoneA", "bldgA");
        await Add("bldgB", "site");
        await Add("zoneB", "bldgB", user); // readable to the branch role, but only reachable through the hidden site / bldgB

        var all = await (await Graph(t.Manager, "expand", Body(Location.EntityId, ids["zoneA"], ",\"depth\":4"))).Json();
        Assert.Equal(ids.Values.Order(), NodeIds(all).Order());

        var branch = t.As(user, TestRoles.TreeBranch);
        var visible = await (await Graph(branch, "expand", Body(Location.EntityId, ids["zoneA"], ",\"depth\":4"))).Json();
        Assert.Equal([ids["bldgA"], ids["zoneA"]], NodeIds(visible).Order());
        var raw = await (await Graph(branch, "expand", Body(Location.EntityId, ids["bldgA"], ",\"depth\":4"))).Content.ReadAsStringAsync();
        Assert.DoesNotContain(ids["site"].ToString(), raw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(ids["zoneB"].ToString(), raw, StringComparison.OrdinalIgnoreCase);
        var path = await (await Graph(branch, "path",
            Body(Location.EntityId, ids["zoneA"], $",\"toEntity\":\"{Location.EntityId}\",\"toId\":\"{ids["zoneB"]}\",\"maxLength\":6"))).Json();
        Assert.False(path.GetProperty("found").GetBoolean());
        var children = await (await Graph(branch, "neighbors", Body(Location.EntityId, ids["bldgA"], ",\"relations\":[\"children\"]"))).Json();
        Assert.Equal([ids["bldgA"], ids["zoneA"]], NodeIds(children).Order());
    }

    [Fact]
    public async Task Requests_AreValidatedAtTheBoundary()
    {
        var t = new Tenant(stack);
        var category = await t.CategoryAsync("V");
        foreach (var body in new[]
        {
            "{}", "[]", Body(Category.EntityId, category, ",\"depth\":9"), Body(Category.EntityId, category, ",\"direction\":\"up\""),
            Body(Category.EntityId, category, ",\"bogus\":1"), Body(Category.EntityId, category, ",\"relations\":[]"),
            Body(Category.EntityId, category, ",\"relations\":[\"nope\"]"), Body(Category.EntityId, category, ",\"limit\":\"5\""),
            $$"""{"entity":"{{Category.EntityId}}","id":"not-a-guid"}""",
        })
            await (await Graph(t.Manager, "expand", body)).Problem(HttpStatusCode.BadRequest);
        await (await Graph(t.Manager, "path", Body(Category.EntityId, category))).Problem(HttpStatusCode.BadRequest);
        await (await Graph(t.Manager, "neighbors", Body("Nope.Entity", category))).Problem(HttpStatusCode.NotFound);
    }
}
