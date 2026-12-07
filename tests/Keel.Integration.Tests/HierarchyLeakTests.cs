using static Keel.Integration.Tests.Http;

namespace Keel.Integration.Tests;

/// <summary>
/// Tree entities (<see cref="Location"/>, <c>[Hierarchy]</c>) under subtree-restricted roles (<see cref="TestRoles.TreeBranch"/>,
/// <see cref="TestRoles.TreeBelow"/>): the caller's visible tree must not reveal the rest of the tree through tree levels and
/// $hasChildren, breadcrumbs (ancestors), tree criteria, lookups, moves, or across tenants. Also: concurrent moves, path
/// correctness after moves, and the depth limit.
/// </summary>
public sealed class HierarchyLeakTests(KeelStack stack)
{
    private static readonly string L = Location.EntityId;

    /// <summary>site → bldgA (managed by <paramref name="manager"/>) → zoneA → aisleA; site → bldgB → zoneB; otherSite.</summary>
    private static async Task<Dictionary<string, Guid>> SeedAsync(Tenant t, Guid manager)
    {
        var ids = new Dictionary<string, Guid>();
        async Task Add(string name, string? parent, Guid? managerId = null)
        {
            var parentJson = parent is null ? "" : $",\"parentId\":\"{ids[parent]}\"";
            var managerJson = managerId is { } m ? $",\"managerId\":\"{m}\"" : "";
            var body = "{\"name\":\"" + name + "\",\"kind\":\"Site\"" + parentJson + managerJson + "}";
            ids[name] = (await (await t.Manager.PostJson(DataUrl(L), body)).Json(HttpStatusCode.Created)).GetProperty("Id").GetGuid();
        }
        await Add("site", null);
        await Add("bldgA", "site", manager);
        await Add("zoneA", "bldgA");
        await Add("aisleA", "zoneA");
        await Add("bldgB", "site");
        await Add("zoneB", "bldgB");
        await Add("otherSite", null);
        return ids;
    }

    private static Task<HttpResponseMessage> Level(HttpClient client, Guid? parent) =>
        client.PostJson(QueryUrl(L), "{\"tree\":{\"parent\":" + (parent is { } p ? $"\"{p}\"" : "null") + "}}");

    private static Task<HttpResponseMessage> Filter(HttpClient client, string op, Guid node, bool orSelf = false) =>
        client.PostJson(QueryUrl(L), "{\"filter\":{\"op\":\"" + op + "\",\"value\":\"" + node + "\"" + (orSelf ? ",\"orSelf\":true" : "") + "}}");

    private static List<string> Names(JsonElement json, string array = "rows") =>
        [.. json.GetProperty(array).EnumerateArray().Select(r => r.GetProperty("Name").GetString()!).Order(StringComparer.Ordinal)];

    private static async Task<string> RawAsync(Task<HttpResponseMessage> response)
    {
        var r = await response;
        return await r.Content.ReadAsStringAsync();
    }

    private static void AssertHides(string raw, Dictionary<string, Guid> ids, params string[] hidden)
    {
        foreach (var name in hidden)
        {
            Assert.DoesNotContain($"\"{name}\"", raw, StringComparison.Ordinal);
            Assert.DoesNotContain(ids[name].ToString(), raw, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task SubtreeRole_SeesItsBranchAsTheWholeTree()
    {
        var t = new Tenant(stack);
        var user = Guid.CreateVersion7();
        var ids = await SeedAsync(t, user);
        var branch = t.As(user, TestRoles.TreeBranch);

        // Roots: the managed node only (its parent is unreadable ⇒ it is a root of the visible tree); $hasChildren counts readable children.
        var roots = await (await Level(branch, null)).Json();
        Assert.Equal(["bldgA"], Names(roots));
        Assert.True(roots.GetProperty("rows")[0].GetProperty("$hasChildren").GetBoolean());
        var rootsRaw = await RawAsync(Level(branch, null));
        AssertHides(rootsRaw, ids, "bldgB", "zoneB", "otherSite");
        Assert.Equal(["zoneA"], Names(await (await Level(branch, ids["bldgA"])).Json()));
        // Children of hidden nodes: empty, never their (readable or not) children.
        Assert.Empty(Names(await (await Level(branch, ids["site"])).Json()));
        Assert.Empty(Names(await (await Level(branch, ids["bldgB"])).Json()));
        Assert.Empty(Names(await (await Level(branch, Guid.CreateVersion7())).Json()));

        // Breadcrumb stops below the first unreadable ancestor.
        var crumbs = await (await branch.GetAsync($"{DataUrl(L, ids["aisleA"])}/ancestors")).Json();
        Assert.Equal(["bldgA", "zoneA"], Names(crumbs, "items"));
        var crumbsRaw = await RawAsync(branch.GetAsync($"{DataUrl(L, ids["aisleA"])}/ancestors"));
        AssertHides(crumbsRaw, ids, "site");
        Assert.Empty(Names(await (await branch.GetAsync($"{DataUrl(L, ids["bldgA"])}/ancestors")).Json(), "items"));
        var hidden = await (await branch.GetAsync($"{DataUrl(L, ids["zoneB"])}/ancestors")).Problem(HttpStatusCode.NotFound);
        Assert.Equal(hidden, await (await branch.GetAsync($"{DataUrl(L, Guid.CreateVersion7())}/ancestors")).Problem(HttpStatusCode.NotFound));

        // Criteria: an unreadable anchor matches nothing (no position oracle); readable anchors work as in the whole tree.
        Assert.Empty(Names(await (await Filter(branch, "isDescendantOf", ids["site"])).Json()));
        Assert.Empty(Names(await (await Filter(branch, "isChildOf", ids["site"])).Json()));
        Assert.Empty(Names(await (await Filter(branch, "isAncestorOf", ids["zoneB"], orSelf: true)).Json()));
        Assert.Equal(["bldgA", "zoneA"], Names(await (await Filter(branch, "isAncestorOf", ids["aisleA"])).Json()));
        Assert.Equal(["aisleA", "zoneA"], Names(await (await Filter(branch, "isDescendantOf", ids["bldgA"])).Json()));
        var whereHidden = await (await branch.PostJson(QueryUrl(L),
            "{\"filter\":{\"op\":\"isAncestorOf\",\"where\":{\"field\":\"Name\",\"op\":\"eq\",\"value\":\"zoneB\"}}}")).Json();
        Assert.Empty(Names(whereHidden));

        // Lookups (parent picker): own branch only; excluding a subtree removes it.
        var lookup = await (await branch.GetAsync(LookupUrl(L) + $"&excludeSubtree={ids["zoneA"]}")).Json();
        Assert.Equal(["bldgA"], Names(lookup, "items"));
    }

    [Fact]
    public async Task StrictlyBelowRole_DoesNotSeeTheAnchorThroughTreeEndpoints()
    {
        var t = new Tenant(stack);
        var user = Guid.CreateVersion7();
        var ids = await SeedAsync(t, user);
        var below = t.As(user, TestRoles.TreeBelow);

        Assert.Equal(["zoneA"], Names(await (await Level(below, null)).Json()));
        Assert.Empty(Names(await (await Level(below, ids["bldgA"])).Json()));
        Assert.Equal(["zoneA"], Names(await (await below.GetAsync($"{DataUrl(L, ids["aisleA"])}/ancestors")).Json(), "items"));
        var raw = await RawAsync(below.GetAsync($"{DataUrl(L, ids["aisleA"])}/ancestors")) + await RawAsync(Level(below, null))
                  + await RawAsync(below.GetAsync(DataUrl(L, ids["zoneA"]))) + await RawAsync(below.PostJson(QueryUrl(L), "{}"))
                  + await RawAsync(below.GetAsync(LookupUrl(L)));
        // The parent member of a visible root is NULL (its parent is unreadable), and filtering on it cannot probe hidden ids.
        Assert.Equal(JsonValueKind.Null, (await (await below.GetAsync(DataUrl(L, ids["zoneA"]))).Json()).GetProperty("ParentId").ValueKind);
        Assert.Empty(Names(await (await below.PostJson(QueryUrl(L),
            "{\"filter\":{\"field\":\"ParentId\",\"op\":\"eq\",\"value\":\"" + ids["bldgA"] + "\"}}")).Json()));
        AssertHides(raw, ids, "bldgA", "site");
        Assert.Empty(Names(await (await Filter(below, "isDescendantOf", ids["bldgA"])).Json()));
    }

    [Fact]
    public async Task Moves_RespectReadability_AndStayInsideTheGrantedBranch()
    {
        var t = new Tenant(stack);
        var user = Guid.CreateVersion7();
        var ids = await SeedAsync(t, user);
        var branch = t.As(user, TestRoles.TreeBranch);

        // A hidden parent is the same 400 as a missing one.
        var missing = await (await branch.PatchJson(DataUrl(L, ids["aisleA"]), $"{{\"parentId\":\"{Guid.CreateVersion7()}\"}}")).Problem(HttpStatusCode.BadRequest);
        Assert.Equal(missing, await (await branch.PatchJson(DataUrl(L, ids["aisleA"]), $"{{\"parentId\":\"{ids["bldgB"]}\"}}")).Problem(HttpStatusCode.BadRequest));
        // Moving to the root leaves the granted branch: the write re-check refuses it.
        await (await branch.PatchJson(DataUrl(L, ids["aisleA"]), "{\"parentId\":null}")).Problem(HttpStatusCode.Forbidden);
        // Inside the branch: allowed, and the manager's whole-tree view agrees.
        await (await branch.PatchJson(DataUrl(L, ids["aisleA"]), $"{{\"parentId\":\"{ids["bldgA"]}\"}}")).Json();
        Assert.Equal(["bldgA", "site"], Names(await (await t.Manager.GetAsync($"{DataUrl(L, ids["aisleA"])}/ancestors")).Json(), "items"));
        // Cycle: translated message, no hidden data.
        var cycle = await (await branch.PatchJson(DataUrl(L, ids["bldgA"]), $"{{\"parentId\":\"{ids["zoneA"]}\"}}")).Json(HttpStatusCode.BadRequest);
        Assert.Equal("keel.tree.cycle", cycle.GetProperty("errorCodes").GetProperty("ParentId")[0].GetString());
        Assert.DoesNotContain(ids["site"].ToString(), cycle.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task OtherTenants_CannotUseTreeEndpointsOrCriteria()
    {
        var t = new Tenant(stack);
        var ids = await SeedAsync(t, Guid.CreateVersion7());
        var foreign = new Tenant(stack);
        await (await foreign.Manager.GetAsync($"{DataUrl(L, ids["aisleA"])}/ancestors")).Problem(HttpStatusCode.NotFound);
        Assert.Empty(Names(await (await Level(foreign.Manager, ids["site"])).Json()));
        Assert.Empty(Names(await (await Filter(foreign.Manager, "isAncestorOf", ids["aisleA"], orSelf: true)).Json()));
        var lookup = await (await foreign.Manager.GetAsync(LookupUrl(L) + $"&excludeSubtree={ids["site"]}")).Json();
        Assert.Empty(Names(lookup, "items"));
        await (await foreign.Manager.PatchJson(DataUrl(L, ids["zoneA"]), "{\"parentId\":null}")).Problem(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ConcurrentOppositeMoves_NeverCreateACycle()
    {
        var t = new Tenant(stack);
        for (var round = 0; round < 5; round++)
        {
            var ids = await SeedAsync(t, Guid.CreateVersion7());
            // bldgA under bldgB and bldgB under bldgA at the same time: at most one may succeed.
            var a = t.Manager.PatchJson(DataUrl(L, ids["bldgA"]), $"{{\"parentId\":\"{ids["bldgB"]}\"}}");
            var b = t.Manager.PatchJson(DataUrl(L, ids["bldgB"]), $"{{\"parentId\":\"{ids["bldgA"]}\"}}");
            var results = await Task.WhenAll(a, b);
            var statuses = string.Join(",", await Task.WhenAll(results.Select(async r => (int)r.StatusCode + " " + await r.Content.ReadAsStringAsync())));
            Assert.True(results.Count(r => r.IsSuccessStatusCode) == 1, statuses);
            Assert.True(results.Count(r => r.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict) == 1, statuses);
            // Paths are consistent: the moved building's breadcrumb is site → other building.
            var moved = results[0].IsSuccessStatusCode ? ("bldgA", "bldgB") : ("bldgB", "bldgA");
            var crumbs = await (await t.Manager.GetAsync($"{DataUrl(L, ids["zoneA"])}/ancestors")).Json();
            var expected = moved.Item1 == "bldgA" ? new[] { "site", "bldgB", "bldgA" } : ["site", "bldgA"];
            Assert.Equal(expected, crumbs.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("Name").GetString()));
            var under = Names(await (await Filter(t.Manager, "isDescendantOf", ids[moved.Item2])).Json());
            Assert.Contains(moved.Item1, under);
        }
    }

    [Fact]
    public async Task DepthLimit_IsEnforced_ForInsertsAndSubtreeMoves()
    {
        var t = new Tenant(stack);
        Guid? parent = null;
        var chain = new List<Guid>();
        for (var i = 0; i < 6; i++)
        {
            var body = "{\"name\":\"n" + i + "\",\"kind\":\"Site\"" + (parent is { } p ? $",\"parentId\":\"{p}\"" : "") + "}";
            parent = (await (await t.Manager.PostJson(DataUrl(L), body)).Json(HttpStatusCode.Created)).GetProperty("Id").GetGuid();
            chain.Add(parent.Value);
        }
        var tooDeep = await (await t.Manager.PostJson(DataUrl(L), $"{{\"name\":\"n6\",\"kind\":\"Site\",\"parentId\":\"{parent}\"}}")).Json(HttpStatusCode.BadRequest);
        Assert.Equal("keel.tree.depth", tooDeep.GetProperty("errorCodes").GetProperty("ParentId")[0].GetString());

        // A two-level subtree moved under the 5th node would end at depth 7.
        var top = (await (await t.Manager.PostJson(DataUrl(L), "{\"name\":\"top\",\"kind\":\"Site\"}")).Json(HttpStatusCode.Created)).GetProperty("Id").GetGuid();
        await (await t.Manager.PostJson(DataUrl(L), $"{{\"name\":\"leaf\",\"kind\":\"Site\",\"parentId\":\"{top}\"}}")).Json(HttpStatusCode.Created);
        var move = await (await t.Manager.PatchJson(DataUrl(L, top), $"{{\"parentId\":\"{chain[4]}\"}}")).Json(HttpStatusCode.BadRequest);
        Assert.Equal("keel.tree.depth", move.GetProperty("errorCodes").GetProperty("ParentId")[0].GetString());
        await (await t.Manager.PatchJson(DataUrl(L, top), $"{{\"parentId\":\"{chain[3]}\"}}")).Json();
    }
}
