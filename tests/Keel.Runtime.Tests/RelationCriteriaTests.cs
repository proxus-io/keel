using Keel.Runtime.Evaluation;
using Keel.Runtime.Json;
using Keel.Security;
using static Keel.Runtime.Tests.SqlAssert;

namespace Keel.Runtime.Tests;

/// <summary>Relation criteria (<see cref="RelationNode"/>): wire format, EXISTS per hop (FK either way, link table either way, tree, depth 2)
/// with the related entity's read predicate in every hop, traversal validation (no oracle), nesting limits, role criteria and the evaluator.</summary>
public sealed class RelationCriteriaTests
{
    private static readonly EntityDescriptor P = Product.Descriptor;
    private static readonly EntityDescriptor C = Category.Descriptor;
    private static readonly EntityDescriptor L = Location.Descriptor;

    /// <summary>Roles: categories restricted by code, products without the category member, tags unreadable.</summary>
    private static readonly SecurityEngine Roles = new(Registry,
    [
        RoleDefinition.Create("CodeA", PermissionPolicy.DenyAllByDefault)
            .Allow(P.Id, Operations.Read)
            .Allow(Tag.EntityId, Operations.Read)
            .AllowObjects(C.Id, Crit.Eq(Category.Fields.Code, Operand.Of("A")), Operations.Read)
            .Build(),
        RoleDefinition.Create("NoCategoryMember", PermissionPolicy.DenyAllByDefault)
            .Allow(P.Id, Operations.Read)
            .Allow(C.Id, Operations.Read)
            .DenyMembers(P.Id, Operations.Read, Product.Fields.CategoryId)
            .Build(),
        RoleDefinition.Create("NoTags", PermissionPolicy.DenyAllByDefault)
            .Allow(P.Id, Operations.Read)
            .Build(),
    ]);

    private static string Sql(EntityDescriptor e, CriteriaNode filter, EntityPermissions? p = null) =>
        Postgres.BuildRows(e, new QueryRequest { Select = ["Name"], Filter = filter }, p ?? Admin(e), Context).Sql;

    private static int CountOf(string text, string part) => (text.Length - text.Replace(part, "", StringComparison.Ordinal).Length) / part.Length;

    [Theory]
    [InlineData("""{"relation":"category","op":"any"}""")]
    [InlineData("""{"relation":"category","op":"none","where":{"field":"Name","op":"contains","value":"x"}}""")]
    [InlineData("""{"relation":"children","op":"any","where":{"field":"Kind","op":"eq","value":0},"depth":2}""")]
    public void Json_RoundTrips(string json) => Assert.Equal(json, CriteriaJson.ToJson(CriteriaJson.Parse(json)));

    [Theory]
    [InlineData("""{"relation":"category"}""")]                                  // no op
    [InlineData("""{"relation":"category","op":"all"}""")]                       // unknown quantifier
    [InlineData("""{"relation":"","op":"any"}""")]                               // empty end
    [InlineData("""{"relation":"category","op":"any","depth":3}""")]             // depth out of range
    [InlineData("""{"relation":"category","op":"any","depth":"2"}""")]           // depth not a number
    [InlineData("""{"relation":"category","op":"any","depth":1.5}""")]
    [InlineData("""{"relation":"category","op":"any","field":"Name"}""")]        // mixed shapes
    [InlineData("""{"relation":"category","op":"any","collection":"Tags"}""")]
    [InlineData("""{"op":"any","depth":2}""")]                                   // no relation
    public void Json_RejectsMalformedNodes(string json) => Assert.ThrowsAny<KeelQueryException>(() => CriteriaJson.Parse(json));

    [Fact]
    public void ForwardReference_IsAnExistsOverTheTarget_WithTenantEdgeAndWhere()
    {
        var spec = Postgres.BuildRows(P, new QueryRequest { Select = ["Name"], Filter = Crit.Related("category", Crit.Eq("Name", Operand.Of("Tools"))) },
            Admin(P), Context);
        Golden(spec,
            """SELECT t."name", t."id" FROM "inventory"."product" AS t WHERE t."tenant_id" = $1 AND EXISTS (SELECT 1 FROM "inventory"."category" AS c1 WHERE c1."tenant_id" = t."tenant_id" AND c1."id" = t."category_id" AND c1."name" = $2) ORDER BY t."id" ASC LIMIT 101""",
            $"p1:Guid={T}", "p2:String=Tools");
    }

    [Fact]
    public void InverseReference_AndNone_UseTheRelatedRowsFk()
    {
        var sql = Sql(C, Crit.NotRelated("products", Crit.Gt("Price", Operand.Of(10))));
        Assert.Contains("""NOT (EXISTS (SELECT 1 FROM "inventory"."product" AS c1 WHERE c1."tenant_id" = t."tenant_id" AND c1."category_id" = t."id" AND c1."price" > $2))""", sql);
    }

    [Fact]
    public void LinkTable_IsJoinedInBothDirections()
    {
        var forward = Sql(P, Crit.Related("tags"));
        Assert.Contains("""EXISTS (SELECT 1 FROM "inventory"."tag" AS c1 WHERE c1."tenant_id" = t."tenant_id" AND EXISTS (SELECT 1 FROM """, forward);
        Assert.Matches("""AS c1l WHERE c1l."tenant_id" = t."tenant_id" AND c1l."product_id" = t."id" AND c1l."tag_id" = c1."id"\)""", forward);
        var inverse = Sql(Tag.Descriptor, Crit.Related("products"));
        Assert.Matches("""AS c1l WHERE c1l."tenant_id" = t."tenant_id" AND c1l."tag_id" = t."id" AND c1l."product_id" = c1."id"\)""", inverse);
    }

    [Fact]
    public void EveryHop_CarriesTheRelatedReadPredicate()
    {
        var sql = Sql(P, Crit.Related("category"), Roles.For(["CodeA"]).For(P));
        Assert.Contains("""c1."id" = t."category_id" AND c1."code" = $2)""", sql);
        // Products as seen from a restricted category: the product read predicate (own products) is inside the hop too.
        var sales = As(C, SampleRoles.SalesRep);
        var inverse = Sql(C, Crit.Related("products", Crit.Gt("Price", Operand.Of(1))), sales);
        Assert.Contains("""c1."category_id" = t."id" AND c1."owner_id" = $2 AND c1."price" > $3)""", inverse);
    }

    [Fact]
    public void Depth2_FollowsATransitiveSelfRelation_ThroughReadableIntermediates()
    {
        var sql = Sql(L, Crit.Related("children", Crit.Eq("Name", Operand.Of("Bin")), depth: 2));
        Assert.Contains("""EXISTS (SELECT 1 FROM "inventory"."location" AS c1 WHERE c1."tenant_id" = t."tenant_id" AND c1."parent_id" = t."id" AND (c1."name" = $2 OR EXISTS (SELECT 1 FROM "inventory"."location" AS c2 WHERE c2."tenant_id" = c1."tenant_id" AND c2."parent_id" = c1."id" AND c2."name" = $3)))""", sql);
        var up = Sql(L, Crit.Related("parent", Crit.Eq("Name", Operand.Of("Site")), depth: 2));
        Assert.Contains("""c1."id" = t."parent_id" AND (c1."name" = $2 OR EXISTS (SELECT 1 FROM "inventory"."location" AS c2 WHERE c2."tenant_id" = c1."tenant_id" AND c2."id" = c1."parent_id" """, up);
        // Without 'where' a second hop adds nothing.
        Assert.Equal(1, CountOf(Sql(L, Crit.Related("children", depth: 2)), "EXISTS"));
        var notTransitive = Assert.Throws<KeelQueryException>(() => Sql(P, Crit.Related("category", depth: 2)));
        Assert.Contains("transitive", notTransitive.Message);
    }

    [Fact]
    public void UnknownAndUntraversableEnds_FailAlike()
    {
        string Error(CriteriaNode filter, EntityPermissions p) => Assert.Throws<KeelQueryException>(() => Sql(P, filter, p)).Message;
        var unknown = Error(Crit.Related("nope"), Admin(P));
        Assert.Equal(unknown.Replace("nope", "category"), Error(Crit.Related("category"), Roles.For(["NoCategoryMember"]).For(P)));
        Assert.Equal(unknown.Replace("nope", "tags"), Error(Crit.Related("tags"), Roles.For(["NoTags"]).For(P)));
        // The walker (saved variants, dashboards) applies the same rule.
        Assert.Throws<KeelQueryException>(() => CriteriaWalker.Validate(Postgres.Resolver, P, Crit.Related("tags"), Roles.For(["NoTags"]).For(P), Context));
        CriteriaWalker.Validate(Postgres.Resolver, P, Crit.Related("tags"), Admin(P), Context);
        // Nested criteria are client criteria of the related entity: fields must be readable there.
        Assert.Throws<KeelQueryException>(() => Sql(C, Crit.Related("products", Crit.Gt("Cost", Operand.Of(1))), As(C, SampleRoles.Sales)));
    }

    [Fact]
    public void Nesting_IsLimitedToTwoRelations_AndWorksInsideCollections()
    {
        var two = Crit.Related("products", Crit.Related("tags", Crit.Eq("Name", Operand.Of("x"))));
        Assert.Equal(2, CountOf(Sql(C, two), "EXISTS (SELECT 1 FROM \"inventory\".\"tag\"") + CountOf(Sql(C, two), "EXISTS (SELECT 1 FROM \"inventory\".\"product\""));
        var three = Crit.Related("products", Crit.Related("category", Crit.Related("products")));
        Assert.Contains("nested at most 2", Assert.Throws<KeelQueryException>(() => Sql(C, three)).Message);
        Assert.Throws<KeelQueryException>(() => CriteriaWalker.Validate(Postgres.Resolver, C, three, Admin(C), Context));
        var inCollection = Sql(C, Crit.Any("Products", Crit.Related("tags")));
        Assert.Contains("""EXISTS (SELECT 1 FROM "inventory"."tag" AS c2 WHERE c2."tenant_id" = c1."tenant_id" """, inCollection);
    }

    [Fact]
    public void RoleCriteria_CannotUseRelations_AndTheEvaluatorRefusesThem()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => new SecurityEngine(Registry,
            [RoleDefinition.Create("Bad", PermissionPolicy.DenyAllByDefault).AllowObjects(P.Id, Crit.Related("category"), Operations.Read).Build()]));
        Assert.Contains("relation criteria", ex.Message);
        var row = new object?[P.Members.Count];
        var eval = new CriteriaEvaluator(Registry, Context);
        Assert.Contains("cannot be evaluated", Assert.Throws<KeelQueryException>(() => eval.Matches(P, Crit.Related("category"), row)).Message);
        Assert.Equal("""{"not":{"relation":"category","op":"any"}}""",
            CriteriaJson.ToJson(Keel.Runtime.Security.CriteriaSimplifier.IsTrue(Crit.Not(Crit.Related("category")), _ => true)));
    }

    [Fact]
    public void Counts_Aggregates_AndExports_ShareTheCompiler()
    {
        var filter = Crit.Related("category", Crit.Eq("Name", Operand.Of("Tools")));
        var groups = Postgres.BuildGroups(P, new QueryRequest { Filter = filter, GroupBy = "Status", Aggregates = [new("Stock", AggregateFunction.Sum)] },
            Admin(P), Context).Sql;
        Assert.Contains("c1.\"id\" = t.\"category_id\"", groups);
        var export = Postgres.BuildExport(P, new QueryRequest { Filter = filter }, Admin(P), Context, 100);
        Assert.Contains("c1.\"id\" = t.\"category_id\"", export.Rows.Sql);
        Assert.Contains("c1.\"id\" = t.\"category_id\"", export.Count.Sql);
    }
}
