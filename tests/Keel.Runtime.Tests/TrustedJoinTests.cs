using Keel.Security;
using static Keel.Runtime.Tests.SqlAssert;
using static Keel.Security.Operations;

namespace Keel.Runtime.Tests;

/// <summary>
/// Security review core-1 at SQL level: permission predicates compile reference paths through TRUSTED joins (no target read predicate,
/// true data); projection, sort and client filters keep CLIENT joins (target read predicate, the caller's view). The two never share
/// a join, and the explain probe shows exactly the enforced form.
/// </summary>
public sealed class TrustedJoinTests
{
    private static readonly SecurityEngine Engine = new(Registry,
    [
        RoleDefinition.Create("SecretDeny")
            .Allow(Product.EntityId, Read | Write | Delete)
            .DenyObjects(Product.EntityId, Crit.Eq("Category.Code", Operand.Of("SEC")), Read | Write | Delete)
            .Allow(Category.EntityId, Read)
            .DenyObjects(Category.EntityId, Crit.Eq(Category.Fields.Code, Operand.Of("SEC")), Read)
            .Build(),
    ]);

    private static EntityPermissions Perms => Engine.For(["SecretDeny"]).For(Product.Descriptor);

    private const string Trusted = """LEFT JOIN "inventory"."category" AS j2 ON j2."tenant_id" = t."tenant_id" AND j2."id" = t."category_id" WHERE""";

    [Fact]
    public void Rows_PermissionPredicateUsesATrustedJoin_ProjectionAndFilterAClientJoin()
    {
        var rows = Postgres.BuildRows(Product.Descriptor, new QueryRequest
        {
            Select = ["Name", "Category.Name"],
            Filter = Crit.Eq("Category.Code", Operand.Of("OTH")),
        }, Perms, Context);
        Golden(rows,
            """SELECT t."name", j1."name", t."id" FROM "inventory"."product" AS t """
            + """LEFT JOIN "inventory"."category" AS j1 ON j1."tenant_id" = t."tenant_id" AND j1."id" = t."category_id" AND NOT ((j1."code" IS NOT NULL AND j1."code" = $2)) """
            + Trusted + """ t."tenant_id" = $1 AND NOT ((j2."code" IS NOT NULL AND j2."code" = $3)) AND j1."code" = $4 ORDER BY t."id" ASC LIMIT 101""",
            $"p1:Guid={T}", "p2:String=SEC", "p3:String=SEC", "p4:String=OTH");
    }

    [Fact]
    public void Get_Update_And_Delete_GuardOverTrueData()
    {
        var get = Postgres.BuildGetById(Product.Descriptor, Key, Perms, Context);
        Assert.Contains("""LEFT JOIN "inventory"."category" AS j2 ON j2."tenant_id" = t."tenant_id" AND j2."id" = t."category_id" WHERE""", get.Sql);
        Assert.Contains("""WHERE t."tenant_id" = $1 AND t."id" = $2 AND NOT ((j2."code" IS NOT NULL AND j2."code" = $4))""", get.Sql);

        foreach (var sql in new[]
                 {
                     Postgres.BuildDelete(Product.Descriptor, Key, Perms, Context).Sql,
                     Postgres.BuildUpdate(Product.Descriptor, Key, Values(), Present(Product.Fields.Name), Perms, Context).Sql,
                 })
        {
            Assert.Contains("""LEFT JOIN "inventory"."category" AS j1 ON j1."tenant_id" = t."tenant_id" AND j1."id" = t."category_id" WHERE""", sql);
            Assert.DoesNotContain("AND NOT ((j1.\"code\" IS NOT NULL AND j1.\"code\" = $3)) WHERE", sql);
        }
    }

    [Fact]
    public void ExplainProbe_ShowsTheEnforcedTrustedJoin()
    {
        var probe = Postgres.BuildPredicateProbe(Product.Descriptor, Perms.ReadPredicate, Perms);
        Assert.Equal("""SELECT t."id" FROM "inventory"."product" AS t LEFT JOIN "inventory"."category" AS j1 ON j1."tenant_id" = t."tenant_id" """
            + """AND j1."id" = t."category_id" WHERE t."tenant_id" = $1 AND (NOT ((j1."code" IS NOT NULL AND j1."code" = $2)))""", probe.Sql);
    }

    private static TypedValue[] Values()
    {
        var values = Product.Descriptor.Members.Select(m => TypedValue.Null(m.DataType)).ToArray();
        values[Product.Descriptor.FindMember(Product.Fields.Name)!.Index] = TypedValue.String("x");
        return values;
    }

    private static bool[] Present(string member)
    {
        var present = new bool[Product.Descriptor.Members.Count];
        present[Product.Descriptor.FindMember(member)!.Index] = true;
        return present;
    }
}
