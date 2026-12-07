using System.Text;
using Keel.Logic;
using Keel.Runtime.Data;
using Keel.Security;

namespace Keel.Runtime.Tests;

/// <summary>Business logic building blocks without a database: registry, annotations, parameters, action permissions, session SQL.</summary>
public sealed class LogicRuntimeTests
{
    private static readonly EntityDescriptor P = Product.Descriptor;
    private const string Activate = "Inventory.Product.Activate";
    private const string AdjustPrice = "Inventory.Product.AdjustPrice";
    private static MemberDescriptor M(string name) => P.FindMember(name)!;
    private static ActionDescriptor Action(string id) => Registry.FindAction(id)!;

    [Fact]
    public void Registry_ListsLogicActionsAndParametersObjects()
    {
        Assert.Equal(["Activate", "Discontinue", "AdjustPrice", "SetStatus"], Registry.ActionsOf(P.Id).Select(a => a.Name));
        Assert.Single(Registry.LogicOf(P.Id));
        Assert.Single(Registry.LogicOf(StockMovement.Descriptor.Id));
        Assert.Contains(Registry.ParametersObjects, p => p.Id == PriceAdjustment.EntityId);
        Assert.Null(Registry.Find(PriceAdjustment.EntityId)); // never a persistent entity

        var adjust = Action(AdjustPrice);
        Assert.Equal((ActionKind.Popup, Selection.Multiple, Operations.Write, "Pricing"), (adjust.Kind, adjust.Selection, adjust.RequiredOperation, adjust.Category));
        Assert.Same(PriceAdjustment.Descriptor, adjust.Parameters);
        var setStatus = Action("Inventory.Product.SetStatus");
        Assert.Equal(ActionKind.SingleChoice, setStatus.Kind);
        Assert.Equal(["Draft", "Active", "Discontinued"], setStatus.Choices.Select(c => c.Value));
        Assert.NotNull(Action(Activate).TargetCriteria);
    }

    [Fact]
    public void Calculated_AndUnique_AreDescribed()
    {
        var margin = Assert.Single(P.Calculated);
        Assert.Equal("Margin", margin.Name);
        Assert.Equal(["Price", "Cost"], margin.DependsOn);
        var unique = Assert.Single(P.UniqueKeys);
        Assert.Equal(["Sku"], unique.Members);
        Assert.Equal("Another product already uses this SKU.", unique.Message);
        Assert.Contains(StockMovement.Descriptor.Rules, r => r.Member == "Quantity");
    }

    [Fact]
    public void New_RunsInitializers_AndSnapshotRoundTrips()
    {
        var product = (Product)P.Type!.New();
        product.Price = 10m;
        product.Cost = 4m;
        var values = ObjectJson.Snapshot(P, product);
        var copy = (Product)ObjectJson.Materialize(P, values);
        Assert.Equal((10m, 4m), (copy.Price, copy.Cost));
        var calculated = ObjectJson.Calculated(P, values);
        Assert.Equal(6m, calculated[0].ToObject());
    }

    [Fact]
    public void CalculatedMembers_FollowReadPermissionOfDependencies()
    {
        var margin = P.Calculated[0];
        Assert.True(Admin(P).CanReadCalculated(margin));
        Assert.True(As(P, SampleRoles.Manager).CanReadCalculated(margin));
        Assert.False(As(P, SampleRoles.Sales).CanReadCalculated(margin)); // Cost is not readable ⇒ Margin would leak it
    }

    [Theory]
    [InlineData("Name", null, "Field 'Name' is required.")]
    [InlineData("Name", "   ", "Field 'Name' is required.")]
    [InlineData("Name", "ok", null)]
    [InlineData("CategoryId", null, null)]
    public void MemberRules_RequiredAndNull(string member, string? value, string? expected) =>
        Assert.Equal(expected, MemberRules.Check(M(member), value, isNew: true));

    [Fact]
    public void MemberRules_LengthRangePrecisionAndDefaults()
    {
        Assert.Contains("exceeds", MemberRules.Check(M("Sku"), new string('x', 500), false));
        Assert.Contains("decimal places", MemberRules.Check(M("Price"), 1.123456m, false));
        Assert.Null(MemberRules.Check(M("Price"), 1.25m, false));
        Assert.Contains("NUL", MemberRules.Check(M("Name"), "a\0b", false));
        // A new object with an unset Guid is missing a value; an existing one may be stored as is.
        Assert.Equal("Field 'OwnerId' is required.", MemberRules.Check(M("OwnerId"), Guid.Empty, isNew: true));
        Assert.Null(MemberRules.Check(M("OwnerId"), Guid.Empty, isNew: false));
        var percent = PriceAdjustment.Descriptor.FindMember("Percent")!;
        Assert.Equal("Field 'Percent' must be between -90 and 500.", MemberRules.Check(percent, 501m, true));
    }

    [Fact]
    public void ParametersReader_DefaultsValuesAndErrors()
    {
        var defaults = (PriceAdjustment)ParametersReader.Read("{}"u8, PriceAdjustment.Descriptor);
        Assert.Equal((10m, null), (defaults.Percent, defaults.Reason));
        var read = (PriceAdjustment)ParametersReader.Read("""{"percent":-5.5,"Reason":"sale"}"""u8, PriceAdjustment.Descriptor);
        Assert.Equal((-5.5m, "sale"), (read.Percent, read.Reason));

        var invalid = Assert.Throws<KeelValidationException>(() => ParametersReader.Read(
            Encoding.UTF8.GetBytes("""{"percent":900,"reason":"__R__"}""".Replace("__R__", new string('r', 201))), PriceAdjustment.Descriptor));
        Assert.Equal(["Percent", "Reason"], invalid.Errors.Keys.Order());
        var typed = Assert.Throws<KeelValidationException>(() => ParametersReader.Read("""{"percent":"abc"}"""u8, PriceAdjustment.Descriptor));
        Assert.True(typed.Errors.ContainsKey("Percent"));

        Assert.Equal("Unknown parameter 'tenantId'.",
            Assert.Throws<KeelQueryException>(() => ParametersReader.Read("""{"tenantId":"x"}"""u8, PriceAdjustment.Descriptor)).Message);
        Assert.Equal("Duplicate parameter 'Percent'.",
            Assert.Throws<KeelQueryException>(() => ParametersReader.Read("""{"percent":1,"Percent":2}"""u8, PriceAdjustment.Descriptor)).Message);
        Assert.Throws<KeelQueryException>(() => ParametersReader.Read("[]"u8, PriceAdjustment.Descriptor));
        Assert.Throws<ArgumentException>(() => ParametersReader.Read("{}"u8, P));
    }

    [Fact]
    public void ValidationException_ShapesMessageAndErrors()
    {
        var single = new KeelValidationException("Price", "Too low.");
        Assert.Equal("Too low.", single.Message);
        Assert.Equal(["Too low."], single.Errors["Price"]);
        var many = new KeelValidationException(new Dictionary<string, string[]> { ["A"] = ["x"], [""] = ["y"] });
        Assert.Equal("One or more validation errors occurred.", many.Message);
        Assert.Equal(400, many.StatusCode);
    }

    [Fact]
    public void CanExecute_FollowsOperationAllowsAndDenies()
    {
        var sales = As(SampleRoles.Sales);
        Assert.True(sales.CanExecute(Action(Activate)));          // Write via object permission (own products)
        Assert.False(sales.CanExecute(Action(AdjustPrice)));      // DenyAction
        Assert.True(As(SampleRoles.Manager).CanExecute(Action(AdjustPrice)));
        Assert.True(As(SampleRoles.Administrator).CanExecute(Action(AdjustPrice)));
        Assert.False(As(SampleRoles.Viewer).CanExecute(Action(Activate)));        // read-only role
        Assert.False(As(SampleRoles.TelemetryOperator).CanExecute(Action(Activate)));
        // Several roles: a deny in any of them wins, even over an administrative role.
        Assert.False(As(SampleRoles.Administrator, SampleRoles.Sales).CanExecute(Action(AdjustPrice)));
    }

    [Fact]
    public void AllowAction_GrantsTheActionButNoData()
    {
        var role = RoleDefinition.Create("Auditor", PermissionPolicy.DenyAllByDefault).AllowAction(Activate).Build();
        var engine = new SecurityEngine(Registry, [role]);
        var auditor = engine.For(["Auditor"]);
        Assert.True(auditor.CanExecute(Action(Activate)));
        Assert.False(auditor.CanExecute(Action(AdjustPrice)));
        Assert.False(auditor.For(P).CanRead); // the endpoint still requires readable (and writable) targets

        var unknown = RoleDefinition.Create("Typo").AllowAction("Inventory.Product.Nope").Build();
        Assert.Throws<InvalidOperationException>(() => new SecurityEngine(Registry, [unknown]));
    }

    [Fact]
    public void SessionLoad_SelectsAllMembers_GuardsOperation_AndLocks()
    {
        var sales = As(P, SampleRoles.Sales);
        var spec = Postgres.BuildSessionLoad(P, new SessionLoad
        {
            Ids = [SqlAssert.Key], Operation = Operations.Write, Lock = true, Take = 1,
            Flags = [Crit.Eq("Status", Operand.Of("Draft"))],
        }, sales, Context);
        Assert.Contains("t.\"cost\"", spec.Sql);                         // full object for server code ...
        Assert.True(spec.Columns.Single(c => c.Name == "Cost").IsInternal); // ... never written to clients
        Assert.EndsWith("LIMIT 1 FOR UPDATE OF t", spec.Sql);
        Assert.Contains("t.\"owner_id\" = $", spec.Sql);                   // Sales read / write object predicate
        Assert.Equal(["$canWrite", "$canDelete", "$version", "$flag0"], spec.Columns.Skip(P.Members.Count).Select(c => c.Name));
        Assert.All(spec.Columns.Skip(P.Members.Count), c => Assert.True(c.IsInternal));

        Assert.Throws<ArgumentException>(() => Postgres.BuildSessionLoad(P, new SessionLoad { Operation = Operations.Create }, sales, Context));
        Assert.Throws<NotSupportedException>(() => ClickHouse.BuildSessionLoad(P, new SessionLoad(), sales, Context));
    }

    [Fact]
    public void UniqueProbe_IsTenantScoped_AndReturnsOnlyExistence()
    {
        var spec = Postgres.BuildUniqueProbe(P, [(M("Sku"), TypedValue.String("S-1"))], SqlAssert.Key, Context);
        Assert.StartsWith("SELECT EXISTS (SELECT 1", spec.Sql);
        Assert.Contains("t.\"tenant_id\" = $1", spec.Sql);
        Assert.Contains("t.\"sku\" = $2", spec.Sql);
        Assert.Contains("t.\"id\" <> $3", spec.Sql);
        Assert.Single(spec.Columns);
    }

    [Fact]
    public void Mutations_TrustOnlyLogicChangedMembers()
    {
        var role = RoleDefinition.Create("Clerk", PermissionPolicy.AllowAllByDefault).DenyMembers(P.Id, Operations.Write, "Price").Build();
        var clerk = new SecurityEngine(Registry, [role]).For(["Clerk"]).For(P);
        var values = ObjectJson.Snapshot(P, P.Type!.New());
        var write = new bool[P.Members.Count];
        write[M("Price").Index] = true;
        Assert.Equal("Field 'Price' is not writable.",
            Assert.Throws<KeelForbiddenException>(() => Postgres.BuildUpdate(P, SqlAssert.Key, values, write, clerk, Context)).Message);
        var trusted = new bool[P.Members.Count];
        trusted[M("Price").Index] = true; // changed by entity logic, not by the caller
        var spec = Postgres.BuildUpdate(P, SqlAssert.Key, values, write, clerk, Context, new MutationOptions { Trusted = trusted });
        Assert.Contains("\"price\" = $", spec.Sql);
        // Trust covers member writes only: the entity-level permission still applies.
        var viewer = As(P, SampleRoles.Viewer);
        Assert.Throws<KeelForbiddenException>(() => Postgres.BuildUpdate(P, SqlAssert.Key, values, write, viewer, Context,
            new MutationOptions { Trusted = trusted }));
    }
}
