using Keel.Runtime.Data;
using Keel.Runtime.Evaluation;

namespace Keel.Runtime.Tests;

/// <summary>
/// Unknown and unreadable fields must be indistinguishable in every channel (filter, sort, select, group, aggregate,
/// reference paths, bodies, in-memory evaluation): same status, same message.
/// </summary>
public sealed class OracleTests
{
    private static readonly EntityPermissions Sales = As(Product.Descriptor, SampleRoles.Sales);

    private static string Message(Action action) => Assert.ThrowsAny<KeelQueryException>(action).Message;

    private static void Use(string channel, string field)
    {
        var p = Product.Descriptor;
        switch (channel)
        {
            case "filter": Postgres.BuildRows(p, new QueryRequest { Filter = Crit.Gt(field, Operand.Of(1)) }, Sales, Context); break;
            case "sort": Postgres.BuildRows(p, new QueryRequest { Sort = [new(field, true)] }, Sales, Context); break;
            case "select": Postgres.BuildRows(p, new QueryRequest { Select = ["Name", field] }, Sales, Context); break;
            case "group": Postgres.BuildGroups(p, new QueryRequest { GroupBy = field }, Sales, Context); break;
            case "aggregate": Postgres.BuildGroups(p, new QueryRequest { Aggregates = [new(field, AggregateFunction.Sum)] }, Sales, Context); break;
            case "evaluate":
                new CriteriaEvaluator(Registry, Context).Evaluate(p, Crit.Gt(field, Operand.Of(1)), new object?[p.Members.Count], Sales);
                break;
        }
    }

    [Theory]
    [InlineData("filter")]
    [InlineData("sort")]
    [InlineData("select")]
    [InlineData("group")]
    [InlineData("aggregate")]
    [InlineData("evaluate")]
    public void UnreadableMember_LooksExactlyLikeUnknownMember(string channel)
    {
        var unreadable = Message(() => Use(channel, Product.Fields.Cost));
        var unknown = Message(() => Use(channel, "Costt"));
        Assert.Equal("Unknown or inaccessible field 'Cost'.", unreadable);
        Assert.Equal("Unknown or inaccessible field 'Costt'.", unknown);
        Assert.Equal(unreadable.Replace("Cost", "X"), unknown.Replace("Costt", "X"));
    }

    [Fact]
    public void ReferencePaths_ToUnreadableTargets_AreInaccessible()
    {
        var sm = StockMovement.Descriptor;
        var perms = As(sm, SampleRoles.Viewer); // Viewer reads StockMovement and Product, but not Product.Cost
        var hidden = Message(() => Postgres.BuildRows(sm, new QueryRequest { Filter = Crit.Gt("Product.Cost", Operand.Of(1)) }, perms, Context));
        var missing = Message(() => Postgres.BuildRows(sm, new QueryRequest { Filter = Crit.Gt("Product.Costt", Operand.Of(1)) }, perms, Context));
        Assert.Equal("Unknown or inaccessible field 'Product.Cost'.", hidden);
        Assert.Equal("Unknown or inaccessible field 'Product.Costt'.", missing);
        // Two hops, a non-reference prefix and the raw FK name with a dot are all "unknown".
        Assert.Equal("Unknown or inaccessible field 'Product.Category.Name'.",
            Message(() => Postgres.BuildRows(sm, new QueryRequest { Sort = [new("Product.Category.Name")] }, perms, Context)));
        Assert.Equal("Unknown or inaccessible field 'ProductId.Name'.",
            Message(() => Postgres.BuildRows(sm, new QueryRequest { Select = ["ProductId.Name"] }, perms, Context)));
    }

    [Fact]
    public void Reference_ToUnreadableTargetType_IsInaccessible_AndNotProjected()
    {
        // TelemetryOperator reads Device but not Warehouse: "Warehouse.Name" is inaccessible and absent from the default projection.
        var d = Device.Descriptor;
        var perms = As(d, SampleRoles.TelemetryOperator);
        Assert.Equal("Unknown or inaccessible field 'Warehouse.Name'.",
            Message(() => Postgres.BuildRows(d, new QueryRequest { Filter = Crit.Eq("Warehouse.Name", Operand.Of("A")) }, perms, Context)));
        var spec = Postgres.BuildRows(d, new QueryRequest(), perms, Context);
        Assert.DoesNotContain(spec.Columns, c => c.Name.StartsWith("Warehouse.", StringComparison.Ordinal));
        Assert.DoesNotContain("JOIN", spec.Sql);
    }

    [Fact]
    public void Body_UnknownAndInaccessible_ShareTheMessage()
    {
        // A create-capable role whose read AND write of Cost are denied: Cost must look unknown.
        var engine = new SecurityEngine(Registry,
            [Keel.Security.RoleDefinition.Create("C").Allow(Product.EntityId, Keel.Security.Operations.Create | Keel.Security.Operations.Read)
                .DenyMembers(Product.EntityId, Keel.Security.Operations.Read | Keel.Security.Operations.Write, Product.Fields.Cost).Build()]);
        var perms = engine.For(["C"]).For(Product.Descriptor);
        var hidden = Message(() => EntityBodyReader.Read("""{"Name":"a","Sku":"b","OwnerId":"33333333-3333-3333-3333-333333333333","Cost":1}""", Product.Descriptor, perms, BodyMode.Create));
        var unknown = Message(() => EntityBodyReader.Read("""{"Name":"a","Sku":"b","OwnerId":"33333333-3333-3333-3333-333333333333","Costt":1}""", Product.Descriptor, perms, BodyMode.Create));
        Assert.Equal("Unknown or inaccessible field 'Cost'.", hidden);
        Assert.Equal("Unknown or inaccessible field 'Costt'.", unknown);
    }

    [Fact]
    public void FieldChecks_AfterReadability_UseSpecificMessages()
    {
        var p = Product.Descriptor;
        Assert.Equal("Field 'Attributes' is not filterable.",
            Message(() => Postgres.BuildRows(p, new QueryRequest { Filter = Crit.IsNull("Attributes") }, Sales, Context)));
        Assert.Equal("Field 'Attributes' is not sortable.",
            Message(() => Postgres.BuildRows(p, new QueryRequest { Sort = [new("Attributes")] }, Sales, Context)));
        Assert.Equal("Field 'Attributes' is not groupable.",
            Message(() => Postgres.BuildGroups(p, new QueryRequest { GroupBy = "Attributes" }, Sales, Context)));
        Assert.Equal("Operator 'contains' is not supported for field 'Price'.",
            Message(() => Postgres.BuildRows(p, new QueryRequest { Filter = Crit.Contains("Price", "1") }, Sales, Context)));
        Assert.Equal("Operator 'lt' is not supported for field 'OwnerId'.",
            Message(() => Postgres.BuildRows(p, new QueryRequest { Filter = Crit.Lt("OwnerId", Operand.Of(Guid.Empty)) }, Sales, Context)));
        Assert.Equal("Aggregate 'sum' is not supported for field 'Name'.",
            Message(() => Postgres.BuildGroups(p, new QueryRequest { Aggregates = [new("Name", AggregateFunction.Sum)] }, Sales, Context)));
        Assert.Equal("Invalid value for field 'Price': expected a number.",
            Message(() => Postgres.BuildRows(p, new QueryRequest { Filter = Crit.Eq("Price", Operand.Of("cheap")) }, Sales, Context)));
        Assert.Equal("Invalid value for field 'Status': expected a declared enum value.",
            Message(() => Postgres.BuildRows(p, new QueryRequest { Filter = Crit.Eq("Status", Operand.Of(7)) }, Sales, Context)));
        Assert.Equal("Variable 'now' cannot be used with field 'OwnerId'.",
            Message(() => Postgres.BuildRows(p, new QueryRequest { Filter = Crit.Eq("OwnerId", Operand.Var("now")) }, Sales, Context)));
        Assert.Equal("Null cannot be compared with field 'Name'; use isNull or isNotNull.",
            Message(() => Postgres.BuildRows(p, new QueryRequest { Filter = Crit.Eq("Name", Operand.Null) }, Sales, Context)));
        Assert.Equal("Invalid value for field 'Stock': expected an integer.",
            Message(() => Postgres.BuildRows(p, new QueryRequest { Filter = Crit.Eq("Stock", new Operand(OperandKind.Number, "99999999999")) }, Sales, Context)));
    }

    [Fact]
    public void TypeLevel_NoRead_Is403()
    {
        var ex = Assert.Throws<KeelForbiddenException>(() =>
            Postgres.BuildRows(Device.Descriptor, new QueryRequest(), As(Device.Descriptor, SampleRoles.Sales), Context));
        Assert.Equal(403, ex.StatusCode);
    }
}
