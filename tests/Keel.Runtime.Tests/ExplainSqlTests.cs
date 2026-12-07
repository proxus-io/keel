using Keel.Security;
using static Keel.Security.Operations;

namespace Keel.Runtime.Tests;

/// <summary>
/// <see cref="SqlCompiler.BuildPredicateProbe"/>: the displayed SQL of a permission predicate. Parameters carry a source label and never a
/// value: the probe is compiled with sentinel values, so nothing of the request (tenant, user, time) can appear in it.
/// </summary>
public sealed class ExplainSqlTests
{
    private static string Labels(PredicateProbe probe) => string.Join(", ", probe.Parameters.Select(p => $"{p.Name}:{p.DataType}:{p.Source}"));

    [Fact]
    public void TruePredicate_OnlyTheTenant()
    {
        var p = As(Product.Descriptor, SampleRoles.Manager);
        var probe = Postgres.BuildPredicateProbe(Product.Descriptor, p.ReadPredicate, p);
        Assert.Equal("""SELECT t."id" FROM "inventory"."product" AS t WHERE t."tenant_id" = $1""", probe.Sql);
        Assert.Equal("$1:Guid:tenant", Labels(probe));
    }

    [Fact]
    public void ObjectCriteria_CurrentUserVariableIsLabelled()
    {
        var p = As(Product.Descriptor, SampleRoles.Sales);
        var probe = Postgres.BuildPredicateProbe(Product.Descriptor, p.WritePredicate, p);
        Assert.Equal("""SELECT t."id" FROM "inventory"."product" AS t WHERE t."tenant_id" = $1 AND (t."owner_id" = $2)""", probe.Sql);
        Assert.Equal("$1:Guid:tenant, $2:Guid:variable:currentUserId", Labels(probe));
    }

    [Fact]
    public void ConstantsNowTodayAndReferenceJoins_AreLabelled_ValuesNeverAppear()
    {
        var engine = new SecurityEngine(Registry, [RoleDefinition.Create("Mixed")
            .Allow(Category.EntityId, Read)
            .AllowObjects(Product.EntityId, Crit.And(Crit.Eq(Product.Fields.Name, Operand.Of("Secret-Constant")),
                Crit.Le(Product.Fields.UpdatedAt, Operand.Var(CriteriaVariables.Now)),
                Crit.Ge(Product.Fields.ReleasedOn, Operand.Var(CriteriaVariables.Today)),
                Crit.Eq("Category.Name", Operand.Of("Tools")),
                Crit.Ne(Product.Fields.OwnerId, Operand.Var(CriteriaVariables.CurrentTenantId))), Read)
            .Build()]);
        var p = engine.For(["Mixed"]).For(Product.Descriptor);
        var probe = Postgres.BuildPredicateProbe(Product.Descriptor, p.ReadPredicate, p);
        Assert.Equal("$1:Guid:tenant, $2:String:constant, $3:DateTime:variable:now, $4:Date:variable:today, $5:String:constant, "
            + "$6:Guid:variable:currentTenantId", Labels(probe));
        Assert.Contains("LEFT JOIN", probe.Sql, StringComparison.Ordinal);
        Assert.DoesNotContain("Secret-Constant", probe.Sql, StringComparison.Ordinal);
        Assert.DoesNotContain(SqlCompiler.ProbeTenant.ToString(), probe.Sql, StringComparison.Ordinal);
    }

    [Fact]
    public void FalsePredicate_CompilesToFalse_AndPermissionsMustMatchTheEntity()
    {
        var p = As(Product.Descriptor, SampleRoles.Sales);
        var probe = Postgres.BuildPredicateProbe(Product.Descriptor, p.DeletePredicate, p);
        Assert.EndsWith("""t."tenant_id" = $1 AND (FALSE)""", probe.Sql, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => Postgres.BuildPredicateProbe(Category.Descriptor, p.ReadPredicate, p));
    }
}
