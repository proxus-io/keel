using Keel.Runtime.Evaluation;
using Keel.Runtime.Json;
using Keel.Security;
using static Keel.Runtime.Tests.SqlAssert;

namespace Keel.Runtime.Tests;

/// <summary>Tree criteria ([Hierarchy]): wire format, SQL over the materialized path (user vs system mode), tree levels, breadcrumbs,
/// parent-picker exclusion, validation and the in-memory evaluator (which refuses them).</summary>
public sealed class TreeCriteriaTests
{
    private static readonly EntityDescriptor L = Location.Descriptor;
    private static readonly Guid SiteA = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");

    /// <summary>Roles: a subtree reader (site A and below), a manager-scoped reader and one without the parent member.</summary>
    private static readonly SecurityEngine Engine = new(Registry,
    [
        RoleDefinition.Create("SiteA", PermissionPolicy.DenyAllByDefault)
            .AllowObjects(L.Id, Crit.IsDescendantOf(SiteA, orSelf: true), Operations.Read | Operations.Write)
            .Build(),
        RoleDefinition.Create("Managed", PermissionPolicy.DenyAllByDefault)
            .AllowObjects(L.Id, Crit.IsDescendantOf(Crit.IsCurrentUser(Location.Fields.ManagerId), orSelf: true), Operations.Read)
            .Build(),
        RoleDefinition.Create("NoParent", PermissionPolicy.DenyAllByDefault)
            .Allow(L.Id, Operations.Read)
            .DenyMembers(L.Id, Operations.Read, Location.Fields.ParentId)
            .Build(),
        RoleDefinition.Create("Reader", PermissionPolicy.DenyAllByDefault).Allow(L.Id, Operations.Read).Build(),
    ]);

    [Theory]
    [InlineData("""{"op":"isDescendantOf","value":"aaaaaaaa-0000-0000-0000-000000000001"}""")]
    [InlineData("""{"op":"isDescendantOf","value":"aaaaaaaa-0000-0000-0000-000000000001","orSelf":true}""")]
    [InlineData("""{"op":"isAncestorOf","value":"aaaaaaaa-0000-0000-0000-000000000001"}""")]
    [InlineData("""{"op":"isChildOf","value":"aaaaaaaa-0000-0000-0000-000000000001"}""")]
    [InlineData("""{"field":"ParentId","op":"isDescendantOf","where":{"field":"Kind","op":"eq","value":0},"orSelf":true}""")]
    public void Json_RoundTrips(string json) => Assert.Equal(json, CriteriaJson.ToJson(CriteriaJson.Parse(json)));

    [Theory]
    [InlineData("""{"op":"isDescendantOf"}""")]                                                    // no anchor
    [InlineData("""{"op":"isDescendantOf","value":"x","where":{"const":true}}""")]                 // both anchors
    [InlineData("""{"op":"isDescendantOf","value":1}""")]                                          // not an id string
    [InlineData("""{"op":"isDescendantOf","var":"currentUserId"}""")]                              // no variables
    [InlineData("""{"op":"isChildOf","value":"x","orSelf":true}""")]                              // orSelf with isChildOf
    [InlineData("""{"field":"Name","op":"eq","value":"x","orSelf":true}""")]                      // orSelf elsewhere
    [InlineData("""{"op":"isDescendantOf","value":"x","compare":"eq"}""")]
    public void Json_RejectsMalformedNodes(string json) => Assert.ThrowsAny<KeelQueryException>(() => CriteriaJson.Parse(json));

    [Fact]
    public void DescendantOf_IsAPathRange_WithTheAnchorReadPredicateInUserMode()
    {
        var spec = Postgres.BuildRows(L, new QueryRequest { Select = ["Name"], Filter = Crit.IsDescendantOf(Key) }, Admin(L), Context);
        Golden(spec,
            """SELECT t."name", t."id" FROM "inventory"."location" AS t WHERE t."tenant_id" = $1 AND EXISTS (SELECT 1 FROM "inventory"."location" AS c1 WHERE c1."tenant_id" = t."tenant_id" AND c1."id" = $2 AND c1."tree_path" <> '' AND t."tree_path" > c1."tree_path" COLLATE "C" AND t."tree_path" < (left(c1."tree_path", -1) || '0') COLLATE "C") ORDER BY t."id" ASC LIMIT 101""",
            $"p1:Guid={T}", $"p2:Guid={K}");

        // A subtree-restricted caller: the outer read predicate (system mode, over the true tree) and, for the client filter's anchor,
        // the read predicate again (an anchor the caller cannot read matches nothing).
        var restricted = Engine.For(["SiteA"]).For(L);
        var sql = Postgres.BuildRows(L, new QueryRequest { Select = ["Name"], Filter = Crit.IsDescendantOf(Key, orSelf: true) }, restricted, Context).Sql;
        Assert.Equal(3, CountOf(sql, "EXISTS (SELECT 1 FROM \"inventory\".\"location\""));
        Assert.Contains("t.\"tree_path\" >= c", sql);
    }

    [Fact]
    public void AncestorOf_ChildOf_AndWhereAnchors_UsePathIdsAndTheParentColumn()
    {
        var admin = Admin(L);
        var ancestors = Postgres.BuildRows(L, new QueryRequest { Select = ["Name"], Filter = Crit.IsAncestorOf(Key) }, admin, Context).Sql;
        Assert.Contains("""t."id" = ANY (string_to_array(btrim(c1."tree_path", '/'), '/')::uuid[]) AND c1."id" <> t."id""", ancestors);
        var children = Postgres.BuildRows(L, new QueryRequest { Select = ["Name"], Filter = Crit.IsChildOf(Key) }, admin, Context).Sql;
        Assert.Contains("""c1."id" = t."parent_id""", children);
        var managed = Postgres.BuildRows(L, new QueryRequest
        {
            Select = ["Name"], Filter = Crit.IsDescendantOf(Crit.IsCurrentUser(Location.Fields.ManagerId)),
        }, admin, Context);
        Assert.Contains("""c1."manager_id" = $2 AND c1."id" = ANY (string_to_array(btrim(t."tree_path", '/'), '/')::uuid[]) AND c1."id" <> t."id""", managed.Sql);
        Assert.Equal($"p2:Guid={U}", $"{managed.Parameters[1].Name}:{managed.Parameters[1].DataType}={managed.Parameters[1].Value}");
    }

    [Fact]
    public void RoleCriteria_CompileOverTheTrueTree_InEveryStatement()
    {
        var p = Engine.For(["Managed"]).For(L);
        var get = Postgres.BuildGetById(L, Key, p, Context).Sql;
        // The read predicate guards the row (over the true tree) and the client join of the parent's caption (an unreadable parent's
        // caption projects NULL).
        Assert.Contains("""c2."manager_id" = $4 AND c2."id" = ANY (string_to_array(btrim(t."tree_path", '/'), '/')::uuid[])""", get);
        Assert.Contains("""c1."manager_id" = $3 AND c1."id" = ANY (string_to_array(btrim(j1."tree_path", '/'), '/')::uuid[])""", get);
        Assert.DoesNotContain("c1.\"id\" <> t.\"id\"", get); // orSelf
        var update = Postgres.BuildUpdate(L, Key, [TypedValue.Guid(Key), TypedValue.String("x"), TypedValue.Null(DataType.String),
                TypedValue.Enum(0), TypedValue.Null(DataType.Guid), TypedValue.Null(DataType.Guid)], [false, true, false, false, false, false],
            Engine.For(["SiteA"]).For(L), Context);
        Assert.Contains("EXISTS (SELECT 1 FROM \"inventory\".\"location\"", update.Sql);
        Assert.Contains(update.ScopeChecks, TreeCriteria.Contains);
    }

    [Fact]
    public void TreeLevel_RootsAreNullOrUnreadableParents_AndRowsCarryHasChildren()
    {
        var restricted = Engine.For(["SiteA"]).For(L);
        var roots = Postgres.BuildRows(L, new QueryRequest { Select = ["Name"], Tree = new TreeLevel(null) }, restricted, Context);
        Assert.Equal("Name:String, Id*:Guid, $hasChildren:Boolean", Columns(roots));
        // Roots: the client join of the parent carries the read predicate, so an unreadable parent is NULL.
        Assert.Matches("""LEFT JOIN "inventory"\."location" AS j1 ON j1\."tenant_id" = t\."tenant_id" AND j1\."id" = t\."parent_id" AND EXISTS""", roots.Sql);
        Assert.Contains("j1.\"id\" IS NULL", roots.Sql);
        // $hasChildren: readable children only.
        Assert.Matches("""EXISTS \(SELECT 1 FROM "inventory"\."location" AS c\d+ WHERE c\d+\."tenant_id" = t\."tenant_id" AND c\d+\."parent_id" = t\."id" AND EXISTS""", roots.Sql);

        var children = Postgres.BuildRows(L, new QueryRequest { Select = ["Name"], Tree = new TreeLevel(Key) }, Admin(L), Context);
        Assert.Contains("c1.\"id\" = t.\"parent_id\"", children.Sql);
        Assert.Throws<KeelQueryException>(() => Postgres.BuildRows(Product.Descriptor, new QueryRequest { Tree = new TreeLevel(null) }, Admin(Product.Descriptor), Context));
        // Cursors are bound to the level.
        var cursor = children.Page!.CreateCursor([TypedValue.Guid(Key)]);
        Assert.Throws<KeelQueryException>(() => Postgres.BuildRows(L, new QueryRequest { Select = ["Name"], Tree = new TreeLevel(null), After = cursor }, Admin(L), Context));
    }

    [Fact]
    public void Breadcrumb_StopsAtTheFirstUnreadableAncestor()
    {
        Guid a = Guid.NewGuid(), b = Guid.NewGuid(), c = Guid.NewGuid(), d = Guid.NewGuid();
        TypedValue[] Row(Guid id, Guid? parent) => [TypedValue.Guid(id), TypedValue.String("n"), parent is { } p ? TypedValue.Guid(p) : TypedValue.Null(DataType.Guid)];
        // a → b → c → d; b is unreadable (not in the rows): the breadcrumb of d is [c].
        Assert.Equal([c], SqlCompiler.Breadcrumb(d, [Row(a, null), Row(c, b), Row(d, c)])!.Select(r => r[0].AsGuid));
        Assert.Equal([a, b, c], SqlCompiler.Breadcrumb(d, [Row(d, c), Row(c, b), Row(b, a), Row(a, null)])!.Select(r => r[0].AsGuid));
        Assert.Empty(SqlCompiler.Breadcrumb(a, [Row(a, null)])!);
        Assert.Null(SqlCompiler.Breadcrumb(d, [Row(a, null)]));

        var spec = Postgres.BuildPathNodes(L, Key, Engine.For(["SiteA"]).For(L), Context);
        Assert.Equal("Id:Guid, Name:String, ParentId*:Guid", Columns(spec));
        Assert.Contains("""t."id" = ANY ((SELECT string_to_array(btrim(c""", spec.Sql);
        Assert.Throws<KeelQueryException>(() => Postgres.BuildPathNodes(L, Key, Engine.For(["NoParent"]).For(L), Context));
    }

    [Fact]
    public void Lookup_ExcludesTheSubtree()
    {
        var spec = Postgres.BuildLookup(L, null, 20, Admin(L), Context, excludeSubtree: Key);
        Assert.Contains("""NOT (EXISTS (SELECT 1 FROM "inventory"."location" AS c1 WHERE c1."tenant_id" = t."tenant_id" AND c1."id" = $2 AND c1."tree_path" <> '' AND t."tree_path" >= c1."tree_path" COLLATE "C""", spec.Sql);
        Assert.Throws<KeelQueryException>(() => Postgres.BuildLookup(Product.Descriptor, null, 20, Admin(Product.Descriptor), Context, excludeSubtree: Key));
    }

    [Fact]
    public void Validation_NotATree_UnreadableParent_ReferenceSubjects()
    {
        var admin = Admin(Product.Descriptor);
        Assert.Contains("not a tree", Assert.Throws<KeelQueryException>(() =>
            Postgres.BuildRows(Product.Descriptor, new QueryRequest { Filter = Crit.IsDescendantOf(Key) }, admin, Context)).Message);
        Assert.Contains("must be a reference", Assert.Throws<KeelQueryException>(() =>
            Postgres.BuildRows(Product.Descriptor, new QueryRequest { Filter = Crit.IsDescendantOf("Name", Key) }, admin, Context)).Message);
        Assert.Contains("not a tree", Assert.Throws<KeelQueryException>(() =>
            Postgres.BuildRows(Product.Descriptor, new QueryRequest { Filter = Crit.IsDescendantOf("CategoryId", Key) }, admin, Context)).Message);
        // Without the parent member the tree is invisible: the same message as an unknown field.
        Assert.Equal(KeelQueryException.Inaccessible("ParentId").Message, Assert.Throws<KeelQueryException>(() =>
            Postgres.BuildRows(L, new QueryRequest { Filter = Crit.IsChildOf(Key) }, Engine.For(["NoParent"]).For(L), Context)).Message);
        Assert.Throws<KeelQueryException>(() => Postgres.BuildRows(L,
            new QueryRequest { Filter = new HierarchyNode(null, HierarchyOperator.ChildOf, Operand.Of(Key), OrSelf: true) }, Admin(L), Context));
        Assert.Throws<KeelQueryException>(() => Postgres.BuildRows(L,
            new QueryRequest { Filter = new HierarchyNode(null, HierarchyOperator.ChildOf, Operand.Of("nope")) }, Admin(L), Context));

        // A reference subject (one hop to a tree entity): the referenced row must stand in the relation.
        var self = Postgres.BuildRows(L, new QueryRequest { Select = ["Name"], Filter = Crit.IsDescendantOf("ParentId", Key) }, Admin(L), Context).Sql;
        Assert.Contains("""EXISTS (SELECT 1 FROM "inventory"."location" AS c1 WHERE c1."tenant_id" = t."tenant_id" AND c1."id" = t."parent_id" AND EXISTS (SELECT 1 FROM "inventory"."location" AS c2""", self);
    }

    [Fact]
    public void Simplifier_TreatsTreeNodesAsTwoValued_AndTheEvaluatorRefusesThem()
    {
        var node = Crit.IsDescendantOf(Key);
        Assert.Equal(new NotNode(node), CriteriaSimplifier.IsTrue(new NotNode(node), _ => true));
        var evaluator = new CriteriaEvaluator(Registry, Context);
        var row = new object?[L.Members.Count];
        Assert.Contains("cannot be evaluated", Assert.Throws<KeelQueryException>(() => evaluator.Matches(L, node, row)).Message);
        Assert.True(TreeCriteria.Contains(Crit.And(Crit.True, Crit.Not(node))));
        Assert.False(TreeCriteria.Contains(Crit.IsNull("Name")));
        CriteriaWalker.Validate(Postgres.Resolver, L, node, null, Context);
    }

    [Fact]
    public void QueryRequest_ReadsAndWritesTheTreeLevel()
    {
        var level = QueryRequestJson.Parse("""{"tree":{"parent":"44444444-4444-4444-4444-444444444444"}}""");
        Assert.Equal(new TreeLevel(Key), level.Tree);
        Assert.Equal(new TreeLevel(null), QueryRequestJson.Parse("""{"tree":{"parent":null}}""").Tree);
        Assert.Equal(new TreeLevel(null), QueryRequestJson.Parse("""{"tree":{}}""").Tree);
        Assert.Null(QueryRequestJson.Parse("""{"tree":null}""").Tree);
        Assert.Contains("\"tree\":{\"parent\":\"44444444-4444-4444-4444-444444444444\"}", QueryRequestJson.ToJson(level));
        Assert.ThrowsAny<KeelQueryException>(() => QueryRequestJson.Parse("""{"tree":{"parent":"x"}}"""));
        Assert.ThrowsAny<KeelQueryException>(() => QueryRequestJson.Parse("""{"tree":{"depth":1}}"""));
    }

    private static int CountOf(string text, string part)
    {
        var n = 0;
        for (var i = text.IndexOf(part, StringComparison.Ordinal); i >= 0; i = text.IndexOf(part, i + 1, StringComparison.Ordinal)) n++;
        return n;
    }
}
