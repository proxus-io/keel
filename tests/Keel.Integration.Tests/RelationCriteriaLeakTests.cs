using static Keel.Integration.Tests.Http;

namespace Keel.Integration.Tests;

/// <summary>
/// Relation criteria (<c>{"relation":..,"op":"any|none","where":..,"depth":2}</c>) through the list, group and count paths under restricted
/// roles: a related object the caller cannot read never satisfies <c>any</c> and is ignored by <c>none</c>, hidden reference members make the
/// relation unknown (same error as a misspelt end), link tables work both ways, depth 2 does not cross hidden nodes, tenants are isolated.
/// </summary>
public sealed class RelationCriteriaLeakTests(KeelStack stack)
{
    private const string P = Product.EntityId;
    private const string C = Category.EntityId;

    private static string Filter(string criteria) => $$"""{"filter":{{criteria}}}""";

    private static async Task<Guid> CreateAsync(HttpClient client, string entity, string json) =>
        (await (await client.PostJson(DataUrl(entity), json)).Json(HttpStatusCode.Created)).GetProperty("Id").GetGuid();

    [Fact]
    public async Task HiddenRelatedObjects_NeverMatchAny_AndAreIgnoredByNone()
    {
        var t = new Tenant(stack);
        var me = Guid.CreateVersion7();
        var tools = await t.CategoryAsync("Tools", TestRoles.PublicCategoryCode);
        var secret = await t.CategoryAsync("Secret", "SEC");
        var empty = await t.CategoryAsync("Empty", TestRoles.PublicCategoryCode);
        var inTools = await t.ProductAsync("inTools", me, category: tools);
        var inSecret = await t.ProductAsync("inSecret", me, category: secret);
        var mineInEmpty = await t.ProductAsync("mineNowhere", me);
        var theirsInEmpty = await t.ProductAsync("theirs", Guid.CreateVersion7(), price: 99m, category: empty);

        // Manager: everything readable.
        Assert.Equal(new[] { inTools, inSecret, theirsInEmpty }.Order(), (await t.Manager.Ids(P, Filter("""{"relation":"category","op":"any"}"""))).Order());
        Assert.Equal([inSecret], await t.Manager.Ids(P, Filter("""{"relation":"category","op":"any","where":{"field":"Name","op":"eq","value":"Secret"}}""")));

        // PublicCatalog: only TOO categories readable. A product in the hidden category behaves like one without a category.
        var catalog = t.As(Guid.CreateVersion7(), TestRoles.PublicCatalog);
        Assert.Equal(new[] { inTools, theirsInEmpty }.Order(), (await catalog.Ids(P, Filter("""{"relation":"category","op":"any"}"""))).Order());
        Assert.Empty(await catalog.Ids(P, Filter("""{"relation":"category","op":"any","where":{"field":"Name","op":"eq","value":"Secret"}}""")));
        Assert.Equal(new[] { inSecret, mineInEmpty }.Order(), (await catalog.Ids(P, Filter("""{"relation":"category","op":"none"}"""))).Order());

        // OwnProducts from the category side: the hidden product of another owner never makes 'Empty' match, and 'none' ignores it.
        var own = t.As(me, TestRoles.OwnProducts);
        Assert.Equal(new[] { tools, secret }.Order(), (await own.Ids(C, Filter("""{"relation":"products","op":"any"}"""))).Order());
        Assert.Empty(await own.Ids(C, Filter("""{"relation":"products","op":"any","where":{"field":"Price","op":"ge","value":50}}""")));
        Assert.Equal([empty], await own.Ids(C, Filter("""{"relation":"products","op":"none"}""")));
        // Nested criteria are client criteria of the related entity: a hidden member fails like an unknown one.
        var hiddenMember = await (await own.PostJson(QueryUrl(C), Filter("""{"relation":"products","op":"any","where":{"field":"Cost","op":"gt","value":0}}""")))
            .Problem(HttpStatusCode.BadRequest);
        var unknownMember = await (await own.PostJson(QueryUrl(C), Filter("""{"relation":"products","op":"any","where":{"field":"Nope","op":"gt","value":0}}""")))
            .Problem(HttpStatusCode.BadRequest);
        Assert.Equal(unknownMember.Replace("Nope", "Cost"), hiddenMember);

        // Grouped and counted queries go through the same compiler.
        var groups = await (await catalog.PostJson(QueryUrl(P), """{"filter":{"relation":"category","op":"any"},"groupBy":"Status"}""")).Json();
        Assert.Equal(2, groups.Groups().Sum(g => g.GetProperty("count").GetInt64()));

        // Another tenant sees none of it, even with matching names.
        var other = new Tenant(stack);
        await other.ProductAsync("x", Guid.CreateVersion7());
        Assert.Empty(await other.Manager.Ids(P, Filter("""{"relation":"category","op":"any","where":{"field":"Name","op":"eq","value":"Secret"}}""")));
    }

    [Fact]
    public async Task HiddenReferenceMember_OrEntity_MakesTheRelationUnknown()
    {
        var t = new Tenant(stack);
        var category = await t.CategoryAsync("Tools");
        await t.ProductAsync("p", Guid.CreateVersion7(), category: category);
        var memberBlind = t.As(Guid.CreateVersion7(), TestRoles.CategoryMemberBlind);
        var entityBlind = t.As(Guid.CreateVersion7(), TestRoles.CategoryBlind);
        var unknown = await (await memberBlind.PostJson(QueryUrl(P), Filter("""{"relation":"nope","op":"any"}"""))).Problem(HttpStatusCode.BadRequest);
        var expected = unknown.Replace("nope", "category");
        Assert.Equal(expected, await (await memberBlind.PostJson(QueryUrl(P), Filter("""{"relation":"category","op":"any"}"""))).Problem(HttpStatusCode.BadRequest));
        Assert.Equal(expected, await (await entityBlind.PostJson(QueryUrl(P), Filter("""{"relation":"category","op":"none"}"""))).Problem(HttpStatusCode.BadRequest));
        // The inverse end is carried by the same member.
        var inverse = await (await memberBlind.PostJson(QueryUrl(C), Filter("""{"relation":"products","op":"any"}"""))).Problem(HttpStatusCode.BadRequest);
        Assert.Equal(unknown.Replace("nope", "products"), inverse);
    }

    [Fact]
    public async Task ManyToMany_WorksBothWays_AndHiddenTagsDoNotCount()
    {
        var t = new Tenant(stack);
        var green = await CreateAsync(t.Manager, Tag.EntityId, """{"name":"Eco","color":"green"}""");
        var red = await CreateAsync(t.Manager, Tag.EntityId, """{"name":"Hot","color":"red"}""");
        var a = await t.ProductAsync("a", Guid.CreateVersion7());
        var b = await t.ProductAsync("b", Guid.CreateVersion7());
        var c = await t.ProductAsync("c", Guid.CreateVersion7());
        async Task Link(Guid product, params Guid[] tags) => await (await t.Manager.PostJson($"{DataUrl(P, product)}/collections/Tags/link",
            $$"""{"ids":[{{string.Join(",", tags.Select(x => $"\"{x}\""))}}]}""")).Json();
        await Link(a, green, red);
        await Link(b, red);

        Assert.Equal(new[] { b, c }.Order(),
            (await t.Manager.Ids(P, Filter("""{"relation":"tags","op":"none","where":{"field":"Color","op":"eq","value":"green"}}"""))).Order());
        Assert.Equal(new[] { a, b }.Order(), (await t.Manager.Ids(P, Filter("""{"relation":"tags","op":"any","where":{"field":"Name","op":"eq","value":"Hot"}}"""))).Order());
        Assert.Equal(new[] { green, red }.Order(), (await t.Manager.Ids(Tag.EntityId, Filter("""{"relation":"products","op":"any","where":{"field":"Name","op":"eq","value":"a"}}"""))).Order());

        var user = t.As(Guid.CreateVersion7(), TestRoles.GreenTags);
        Assert.Equal([a], await user.Ids(P, Filter("""{"relation":"tags","op":"any"}""")));
        Assert.Empty(await user.Ids(P, Filter("""{"relation":"tags","op":"any","where":{"field":"Name","op":"eq","value":"Hot"}}""")));
        Assert.Equal(new[] { b, c }.Order(), (await user.Ids(P, Filter("""{"relation":"tags","op":"none"}"""))).Order());
    }

    [Fact]
    public async Task Depth2_FollowsTheTree_OnlyThroughReadableNodes()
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
        await Add("binA", "zoneA");
        await Add("bldgB", "site");
        await Add("zoneB", "bldgB", user);

        string Grand(string name) => Filter($$"""{"relation":"children","op":"any","where":{"field":"Name","op":"eq","value":"{{name}}"},"depth":2}""");
        Assert.Equal(new[] { ids["site"], ids["bldgA"] }.Order(), (await t.Manager.Ids(Location.EntityId, Grand("zoneA"))).Order());
        Assert.Equal(new[] { ids["site"], ids["bldgB"] }.Order(), (await t.Manager.Ids(Location.EntityId, Grand("zoneB"))).Order());
        Assert.Equal(new[] { ids["zoneA"], ids["bldgA"] }.Order(), (await t.Manager.Ids(Location.EntityId, Grand("binA"))).Order());
        var oneHop = Filter("""{"relation":"children","op":"any","where":{"field":"Name","op":"eq","value":"binA"}}""");
        Assert.Equal([ids["zoneA"]], await t.Manager.Ids(Location.EntityId, oneHop));

        // The branch user reads bldgA, zoneA, binA and zoneB (not site, not bldgB): nothing is reached through hidden nodes.
        var branch = t.As(user, TestRoles.TreeBranch);
        Assert.Equal(new[] { ids["bldgA"], ids["zoneA"] }.Order(), (await branch.Ids(Location.EntityId, Grand("binA"))).Order());
        Assert.Empty(await branch.Ids(Location.EntityId, Grand("zoneB")));
        var upward = Filter("""{"relation":"parent","op":"any","where":{"field":"Name","op":"eq","value":"site"},"depth":2}""");
        Assert.Empty(await branch.Ids(Location.EntityId, upward));
        Assert.Equal(new[] { ids["bldgA"], ids["zoneA"], ids["bldgB"], ids["zoneB"] }.Order(), (await t.Manager.Ids(Location.EntityId, upward)).Order());
        var notTransitive = await (await t.Manager.PostJson(QueryUrl(P), Filter("""{"relation":"category","op":"any","depth":2}"""))).Problem(HttpStatusCode.BadRequest);
        Assert.Contains("transitive", notTransitive);
    }
}
