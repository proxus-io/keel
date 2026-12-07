using Keel.Data.Postgres;
using Keel.Runtime.I18n;
using Keel.Security;

namespace Keel.Data.Tests.Postgres;

/// <summary>
/// Tree entities ([Hierarchy], <see cref="Location"/>) against PostgreSQL: materialized paths on insert and move (whole subtree, one
/// transaction), cycle rejection, the depth limit, concurrent moves, delete restrict, tree levels / breadcrumbs as a subtree-restricted
/// caller sees them, and object criteria with tree operators (reads and the write re-check).
/// </summary>
public sealed class TreeTests(PostgresFixture pg)
{
    private static readonly EntityDescriptor L = Location.Descriptor;
    /// <summary>The node id that the "Under" role is anchored at (ids are per tenant: every test tenant has its own node with it).</summary>
    private static readonly Guid Anchor = Guid.Parse("7ee00000-0000-7000-8000-000000000001");

    private static readonly SecurityEngine Roles = new(Registry,
    [
        RoleDefinition.Create("Under", PermissionPolicy.DenyAllByDefault)
            .AllowObjects(L.Id, Crit.IsDescendantOf(Anchor, orSelf: true), Operations.Read | Operations.Write)
            .Allow(L.Id, Operations.Create)
            .Build(),
        RoleDefinition.Create("Strict", PermissionPolicy.DenyAllByDefault)
            .AllowObjects(L.Id, Crit.IsDescendantOf(Anchor), Operations.Read)
            .Build(),
        RoleDefinition.Create("Managed", PermissionPolicy.DenyAllByDefault)
            .AllowObjects(L.Id, Crit.IsDescendantOf(Crit.IsCurrentUser(Location.Fields.ManagerId), orSelf: true), Operations.Read)
            .Build(),
    ]);

    private static KeelSession As(PostgresExecutor executor, Guid tenant, string role, Guid? user = null) =>
        KeelSession.Open(executor, new CurrentUser(user ?? Guid.CreateVersion7(), tenant, role, [role]), Roles.For([role]), Now);

    private KeelSession System(Guid tenant) => KeelSession.CreateSystem(pg.Executor, tenant, "test", Now);

    /// <summary>site(Anchor) → building → zone → aisle, and a second site with one building. Returns the ids by name.</summary>
    private async Task<Dictionary<string, Guid>> SeedAsync(Guid tenant, Guid? manager = null)
    {
        await using var s = System(tenant);
        var site = (Location)s.Create(L, Anchor).Object;
        site.Name = "site";
        var building = Child(s, site, "building");
        building.ManagerId = manager;
        var zone = Child(s, building, "zone");
        var aisle = Child(s, zone, "aisle");
        var other = s.Create<Location>();
        other.Name = "other";
        var otherBuilding = Child(s, other, "otherBuilding");
        await s.CommitAsync();
        return new[] { site, building, zone, aisle, other, otherBuilding }.ToDictionary(l => l.Name, l => l.Id);
    }

    private static Location Child(KeelSession s, Location parent, string name)
    {
        var l = s.Create<Location>();
        l.Name = name;
        l.ParentId = parent.Id;
        return l;
    }

    private async Task<Dictionary<string, string>> PathsAsync(Guid tenant) =>
        (await pg.AdminQueryAsync($"SELECT name || '=' || tree_path FROM inventory.location WHERE tenant_id = '{tenant}'"))
        .Select(r => r.Split('=')).ToDictionary(p => p[0], p => p[1]);

    private static string Seg(Guid id) => id.ToString("N") + "/";

    private async Task MoveAsync(Guid tenant, Guid node, Guid? parent)
    {
        await using var s = System(tenant);
        var l = (await s.GetAsync<Location>(node))!;
        l.ParentId = parent;
        await s.CommitAsync();
    }

    [Fact]
    public async Task Insert_SetsPaths_ParentsFirst_InOneCommit()
    {
        var tenant = Guid.CreateVersion7();
        var ids = await SeedAsync(tenant);
        var paths = await PathsAsync(tenant);
        Assert.Equal("/" + Seg(Anchor), paths["site"]);
        Assert.Equal("/" + Seg(Anchor) + Seg(ids["building"]) + Seg(ids["zone"]) + Seg(ids["aisle"]), paths["aisle"]);
        Assert.Equal("/" + Seg(ids["other"]) + Seg(ids["otherBuilding"]), paths["otherBuilding"]);
    }

    [Fact]
    public async Task Move_RewritesTheWholeSubtree_AndRootsMoveToo()
    {
        var tenant = Guid.CreateVersion7();
        var ids = await SeedAsync(tenant);
        await MoveAsync(tenant, ids["zone"], ids["otherBuilding"]);
        var paths = await PathsAsync(tenant);
        var otherBuilding = "/" + Seg(ids["other"]) + Seg(ids["otherBuilding"]);
        Assert.Equal(otherBuilding + Seg(ids["zone"]), paths["zone"]);
        Assert.Equal(otherBuilding + Seg(ids["zone"]) + Seg(ids["aisle"]), paths["aisle"]);
        Assert.Equal("/" + Seg(Anchor) + Seg(ids["building"]), paths["building"]); // siblings and ancestors untouched

        await MoveAsync(tenant, ids["zone"], null); // becomes a root
        paths = await PathsAsync(tenant);
        Assert.Equal("/" + Seg(ids["zone"]) + Seg(ids["aisle"]), paths["aisle"]);
    }

    [Fact]
    public async Task Cycles_AreRejected_WithATranslatedValidationError()
    {
        var tenant = Guid.CreateVersion7();
        var ids = await SeedAsync(tenant);
        foreach (var target in new[] { ids["building"], ids["aisle"] })
        {
            await using var s = System(tenant);
            s.Text = TranslationCatalog.Default.For("tr");
            var building = (await s.GetAsync<Location>(ids["building"]))!;
            building.ParentId = target; // itself, then its own descendant
            var ex = await Assert.ThrowsAsync<KeelValidationException>(async () => await s.CommitAsync());
            Assert.Equal([MessageCodes.TreeCycle], ex.ErrorCodes!["ParentId"]);
            Assert.Contains("alt öğelerinden", ex.Errors["ParentId"][0]);
        }
        Assert.Equal("/" + Seg(Anchor) + Seg(ids["building"]), (await PathsAsync(tenant))["building"]);
    }

    [Fact]
    public async Task DepthLimit_CountsTheMovedSubtree()
    {
        var tenant = Guid.CreateVersion7();
        var ids = await SeedAsync(tenant); // site(1) building(2) zone(3) aisle(4); MaxDepth = 6
        await using (var s = System(tenant))
        {
            var bin = s.Create<Location>();
            bin.Name = "bin";
            bin.ParentId = ids["aisle"]; // depth 5
            var deeper = Child(s, bin, "deeper"); // depth 6
            await s.CommitAsync();
            ids["deeper"] = deeper.Id;
        }
        await using (var s = System(tenant))
        {
            var tooDeep = s.Create<Location>();
            tooDeep.Name = "tooDeep";
            tooDeep.ParentId = ids["deeper"]; // depth 7
            var ex = await Assert.ThrowsAsync<KeelValidationException>(async () => await s.CommitAsync());
            Assert.Equal([MessageCodes.TreeDepth], ex.ErrorCodes!["ParentId"]);
            Assert.Contains("6", ex.Errors["ParentId"][0]);
        }
        // Moving the building (height 5) under the other site's building would make the deepest node level 7.
        await using (var s = System(tenant))
        {
            var building = (await s.GetAsync<Location>(ids["building"]))!;
            building.ParentId = ids["otherBuilding"];
            var ex = await Assert.ThrowsAsync<KeelValidationException>(async () => await s.CommitAsync());
            Assert.Equal([MessageCodes.TreeDepth], ex.ErrorCodes!["ParentId"]);
        }
        await MoveAsync(tenant, ids["zone"], ids["other"]); // zone subtree height 4 under a level-1 node: deepest level 5
    }

    [Fact]
    public async Task ConcurrentOppositeMoves_NeverBuildACycle()
    {
        var tenant = Guid.CreateVersion7();
        var ids = await SeedAsync(tenant);
        // building → other's building, and other → under building's zone, at the same time: exactly one may win.
        var results = await Task.WhenAll(
            Task.Run(async () => { try { await MoveAsync(tenant, ids["other"], ids["zone"]); return true; } catch (KeelValidationException) { return false; } }),
            Task.Run(async () => { try { await MoveAsync(tenant, ids["site"], ids["otherBuilding"]); return true; } catch (KeelValidationException) { return false; } }));
        Assert.Single(results, r => r);
        // Every stored path is consistent with the parent chain (no cycle, no stale prefix).
        var bad = await pg.AdminQueryAsync(
            $"SELECT c.name FROM inventory.location c LEFT JOIN inventory.location p ON p.tenant_id = c.tenant_id AND p.id = c.parent_id " +
            $"WHERE c.tenant_id = '{tenant}' AND c.tree_path <> coalesce(p.tree_path, '/') || replace(c.id::text, '-', '') || '/'");
        Assert.Empty(bad);
    }

    [Fact]
    public async Task ConcurrentSwap_OneWins_TheOtherIsACycle()
    {
        for (var round = 0; round < 5; round++)
        {
            var tenant = Guid.CreateVersion7();
            var ids = await SeedAsync(tenant);
            var results = await Task.WhenAll(
                Task.Run(async () => { try { await MoveAsync(tenant, ids["building"], ids["otherBuilding"]); return true; } catch (KeelValidationException) { return false; } }),
                Task.Run(async () => { try { await MoveAsync(tenant, ids["otherBuilding"], ids["building"]); return true; } catch (KeelValidationException) { return false; } }));
            Assert.Single(results, r => r);
        }
    }

    [Fact]
    public async Task InsertUnderAConcurrentlyMovedNode_GetsTheMovedPath()
    {
        var tenant = Guid.CreateVersion7();
        var ids = await SeedAsync(tenant);
        await using var mover = System(tenant);
        var zone = (await mover.GetAsync<Location>(ids["zone"]))!;
        zone.ParentId = ids["other"];
        await mover.FlushAsync(); // holds the tree lock and the moved rows
        var insert = Task.Run(async () =>
        {
            await using var s = System(tenant);
            var bin = s.Create<Location>();
            bin.Name = "bin";
            bin.ParentId = ids["aisle"];
            await s.CommitAsync();
            return bin.Id;
        });
        await Task.Delay(300);
        Assert.False(insert.IsCompleted);
        await mover.CommitAsync();
        var bin = await insert;
        Assert.Equal("/" + Seg(ids["other"]) + Seg(ids["zone"]) + Seg(ids["aisle"]) + Seg(bin), (await PathsAsync(tenant))["bin"]);
    }

    [Fact]
    public async Task Delete_IsRestrictedWhileChildrenExist()
    {
        var tenant = Guid.CreateVersion7();
        var ids = await SeedAsync(tenant);
        await using (var s = System(tenant))
        {
            s.Delete((await s.GetAsync<Location>(ids["zone"]))!);
            await Assert.ThrowsAnyAsync<KeelException>(async () => await s.CommitAsync());
        }
        await using (var s = System(tenant))
        {
            s.Delete((await s.GetAsync<Location>(ids["aisle"]))!);
            await s.CommitAsync();
        }
    }

    [Fact]
    public async Task SubtreeRole_ReadsAndWritesOnlyUnderItsNode_AndCannotMoveNodesOut()
    {
        var tenant = Guid.CreateVersion7();
        var ids = await SeedAsync(tenant);
        await using (var s = As(pg.Executor, tenant, "Under"))
        {
            var visible = await s.QueryAsync<Location>();
            Assert.Equal(["aisle", "building", "site", "zone"], visible.Select(l => l.Name).Order(StringComparer.Ordinal));
            Assert.Null(await s.GetAsync<Location>(ids["other"]));
            // Creating under its node is fine; the new row is re-checked in SQL after its path is set.
            var bin = s.Create<Location>();
            bin.Name = "bin";
            bin.ParentId = ids["aisle"];
            await s.CommitAsync();
        }
        await using (var s = As(pg.Executor, tenant, "Under"))
        {
            // A new root is outside the subtree: 403 (rolled back).
            var root = s.Create<Location>();
            root.Name = "root";
            await Assert.ThrowsAsync<KeelForbiddenException>(async () => await s.CommitAsync());
        }
        await using (var s = As(pg.Executor, tenant, "Under"))
        {
            // Moving a node out of the subtree (under a root it cannot read) fails like a missing reference ...
            var zone = (await s.GetAsync<Location>(ids["zone"]))!;
            zone.ParentId = ids["other"];
            await Assert.ThrowsAnyAsync<KeelException>(async () => await s.CommitAsync());
        }
        await using (var s = As(pg.Executor, tenant, "Under"))
        {
            // ... and making it a root fails the write re-check (the path is updated first, then checked).
            var zone = (await s.GetAsync<Location>(ids["zone"]))!;
            zone.ParentId = null;
            await Assert.ThrowsAsync<KeelForbiddenException>(async () => await s.CommitAsync());
        }
        Assert.Equal("/" + Seg(Anchor) + Seg(ids["building"]) + Seg(ids["zone"]), (await PathsAsync(tenant))["zone"]);
    }

    [Fact]
    public async Task TreeLevels_AndBreadcrumbs_ShowOnlyTheVisibleTree()
    {
        var tenant = Guid.CreateVersion7();
        var ids = await SeedAsync(tenant);
        var context = new CriteriaContext(Guid.CreateVersion7(), tenant, Now);
        async Task<List<(string Name, bool HasChildren)>> Level(string role, Guid? parent)
        {
            using var doc = await Json(w => pg.Executor.QueryAsync(L, new QueryRequest { Select = ["Name"], Tree = new TreeLevel(parent) },
                Roles.For([role]).For(L), context, w));
            return [.. doc.RootElement.GetProperty("rows").EnumerateArray()
                .Select(r => (r.GetProperty("Name").GetString()!, r.GetProperty("$hasChildren").GetBoolean())).OrderBy(r => r.Item1, StringComparer.Ordinal)];
        }
        // "Strict" reads below the site only: the building is a root of its visible tree; the site and the other branch never show.
        Assert.Equal([("building", true)], await Level("Strict", null));
        Assert.Equal([("zone", true)], await Level("Strict", ids["building"]));
        Assert.Empty(await Level("Strict", Anchor)); // an unreadable parent has no visible children
        Assert.Empty(await Level("Strict", ids["other"]));
        Assert.Equal([("site", true)], await Level("Under", null));
        Assert.Equal([("aisle", false)], await Level("Under", ids["zone"]));

        // Breadcrumb of the aisle: the readable chain above it, stopping at the first unreadable ancestor (the site for "Strict").
        async Task<List<string>> Crumbs(string role, Guid node)
        {
            var spec = Pg.BuildPathNodes(L, node, Roles.For([role]).For(L), context);
            var rows = await pg.Executor.ReadRowsAsync(spec, context);
            return SqlCompiler.Breadcrumb(node, rows) is { } chain ? [.. chain.Select(r => r[1].AsString)] : ["404"];
        }
        Assert.Equal(["building", "zone"], await Crumbs("Strict", ids["aisle"]));
        Assert.Equal(["site", "building", "zone"], await Crumbs("Under", ids["aisle"]));
        Assert.Equal(["404"], await Crumbs("Strict", Anchor));
        Assert.Equal(["404"], await Crumbs("Strict", ids["otherBuilding"]));
    }

    [Fact]
    public async Task ManagedNodes_GrantTheirSubtrees()
    {
        var tenant = Guid.CreateVersion7();
        var manager = Guid.CreateVersion7();
        var ids = await SeedAsync(tenant, manager);
        await using var s = As(pg.Executor, tenant, "Managed", manager);
        Assert.Equal(["aisle", "building", "zone"], (await s.QueryAsync<Location>()).Select(l => l.Name).Order(StringComparer.Ordinal));
        await using var stranger = As(pg.Executor, tenant, "Managed");
        Assert.Empty(await stranger.QueryAsync<Location>());
        // Another tenant's identical ids never leak in.
        Assert.Empty(await As(pg.Executor, Guid.CreateVersion7(), "Managed", manager).QueryAsync<Location>());
        _ = ids;
    }
}
