using Keel.Runtime.Json;
using Keel.Security;
using static Keel.Security.Operations;

namespace Keel.Runtime.Tests;

/// <summary>Type/object/member permissions of every sample role, role unions, deny-wins and unknown roles.</summary>
public sealed class SecurityMatrixTests
{
    private static readonly EntityDescriptor[] All =
        [Category.Descriptor, Customer.Descriptor, Product.Descriptor, StockMovement.Descriptor, Warehouse.Descriptor, Device.Descriptor, SensorReading.Descriptor];

    private static string Ops(EntityPermissions p) =>
        (p.CanRead ? "R" : "-") + (p.CanWrite ? "W" : "-") + (p.CanCreate ? "C" : "-") + (p.CanDelete ? "D" : "-") + (p.CanNavigate ? "N" : "-");

    private static string Json(CriteriaNode node) => CriteriaJson.ToJson(node);

    private static void AssertTypeMatrix(string[] roles, params string[] expected)
    {
        var effective = Engine.For(roles);
        Assert.Equal(expected, All.Select(e => $"{e.Name}:{Ops(effective.For(e))}"));
    }

    [Fact]
    public void Administrator_AllowsEverything()
    {
        AssertTypeMatrix([SampleRoles.Administrator],
            "Category:RWCDN", "Customer:RWCDN", "Product:RWCDN", "StockMovement:RWCDN", "Warehouse:RWCDN", "Device:RWCDN", "SensorReading:RWCDN");
        var p = Admin(Product.Descriptor);
        Assert.True(As(SampleRoles.Administrator).IsAdministrative);
        Assert.All(Product.Descriptor.Members, m => Assert.True(p.CanReadMember(m.Index)));
        Assert.False(p.CanWriteMember(Product.Descriptor.KeyIndex));
        Assert.Same(ConstantNode.True, p.ReadPredicate);
    }

    [Fact]
    public void Manager_AllowAllPolicy()
    {
        AssertTypeMatrix([SampleRoles.Manager],
            "Category:RWCDN", "Customer:RWCDN", "Product:RWCDN", "StockMovement:RWCDN", "Warehouse:RWCDN", "Device:RWCDN", "SensorReading:RWCDN");
        var p = As(Product.Descriptor, SampleRoles.Manager);
        Assert.True(p.CanReadMember(Product.Fields.Cost));
        Assert.True(p.CanWriteMember(Product.Fields.Cost));
        Assert.False(As(SampleRoles.Manager).IsAdministrative);
    }

    [Fact]
    public void Sales_TypeObjectAndMemberRules()
    {
        AssertTypeMatrix([SampleRoles.Sales],
            "Category:R---N", "Customer:RWCDN", "Product:RWC-N", "StockMovement:R-C--", "Warehouse:R----", "Device:-----", "SensorReading:-----");
        var p = As(Product.Descriptor, SampleRoles.Sales);
        Assert.Same(ConstantNode.True, p.ReadPredicate);                 // type-level read
        Assert.Equal("""{"field":"OwnerId","op":"eq","var":"currentUserId"}""", Json(p.WritePredicate)); // object-level write
        Assert.Same(ConstantNode.False, p.DeletePredicate);
        Assert.False(p.CanReadMember(Product.Fields.Cost));             // member deny
        Assert.True(p.CanWriteMember(Product.Fields.Cost));             // deny was Read only
        Assert.True(p.CanReadMember(Product.Fields.Id));
        Assert.True(p.CanReadMember(Product.Fields.Price));
        Assert.False(p.CanWriteMember(Product.Fields.Id));              // key never writable
        Assert.True(p.CanCreateMember(Product.Descriptor.KeyIndex));    // key may be supplied on create
        var category = As(Category.Descriptor, SampleRoles.Sales);
        Assert.False(category.CanWriteMember(Category.Fields.Name));
        Assert.False(category.CanCreateMember(Category.Descriptor.FindMember(Category.Fields.Name)!.Index));
    }

    [Fact]
    public void Viewer_ReadOnlyPolicy_WithTypeAndMemberDeny()
    {
        AssertTypeMatrix([SampleRoles.Viewer],
            "Category:R---N", "Customer:R---N", "Product:R---N", "StockMovement:R---N", "Warehouse:R---N", "Device:R---N", "SensorReading:----N");
        Assert.False(As(Product.Descriptor, SampleRoles.Viewer).CanReadMember(Product.Fields.Cost));
        Assert.Same(ConstantNode.False, As(SensorReading.Descriptor, SampleRoles.Viewer).ReadPredicate);
        Assert.All(SensorReading.Descriptor.Members, m => Assert.False(As(SensorReading.Descriptor, SampleRoles.Viewer).CanReadMember(m.Index)));
    }

    [Fact]
    public void TelemetryOperator()
    {
        AssertTypeMatrix([SampleRoles.TelemetryOperator],
            "Category:-----", "Customer:-----", "Product:-----", "StockMovement:-----", "Warehouse:-----", "Device:R---N", "SensorReading:R-C-N");
    }

    [Fact]
    public void MultiRole_Union_And_DenyWins()
    {
        // Union: Sales + Viewer reads everything Viewer reads, writes what Sales writes; Cost stays hidden (both deny).
        AssertTypeMatrix([SampleRoles.Sales, SampleRoles.Viewer],
            "Category:R---N", "Customer:RWCDN", "Product:RWC-N", "StockMovement:R-C-N", "Warehouse:R---N", "Device:R---N", "SensorReading:----N");
        // Deny wins across roles: Viewer's type deny beats Manager's AllowAll and TelemetryOperator's explicit allow.
        AssertTypeMatrix([SampleRoles.Manager, SampleRoles.Viewer],
            "Category:RWCDN", "Customer:RWCDN", "Product:RWCDN", "StockMovement:RWCDN", "Warehouse:RWCDN", "Device:RWCDN", "SensorReading:-WCDN");
        AssertTypeMatrix([SampleRoles.TelemetryOperator, SampleRoles.Viewer],
            "Category:R---N", "Customer:R---N", "Product:R---N", "StockMovement:R---N", "Warehouse:R---N", "Device:R---N", "SensorReading:--C-N");
        // Member deny of one role beats the type-level allow of another.
        var mgrSales = As(Product.Descriptor, SampleRoles.Manager, SampleRoles.Sales);
        Assert.False(mgrSales.CanReadMember(Product.Fields.Cost));
        Assert.Same(ConstantNode.True, mgrSales.WritePredicate); // Manager's type-level write subsumes Sales' object write
        // Administrative overrides everything.
        AssertTypeMatrix([SampleRoles.Viewer, SampleRoles.Administrator],
            "Category:RWCDN", "Customer:RWCDN", "Product:RWCDN", "StockMovement:RWCDN", "Warehouse:RWCDN", "Device:RWCDN", "SensorReading:RWCDN");
    }

    [Fact]
    public void UnknownRoles_GrantNothing_AndCacheBySortedKnownSet()
    {
        AssertTypeMatrix(["Bogus", "administrator"],
            "Category:-----", "Customer:-----", "Product:-----", "StockMovement:-----", "Warehouse:-----", "Device:-----", "SensorReading:-----");
        Assert.Empty(Engine.For(["Bogus"]).Roles);
        Assert.Same(Engine.For([SampleRoles.Sales, SampleRoles.Viewer]), Engine.For([SampleRoles.Viewer, "Bogus", SampleRoles.Sales, SampleRoles.Sales]));
        Assert.Equal([SampleRoles.Sales, SampleRoles.Viewer], Engine.For([SampleRoles.Viewer, SampleRoles.Sales]).Roles);
        var user = new CurrentUser(UserId, Tenant, "u", [SampleRoles.Viewer, SampleRoles.Sales]);
        Assert.Same(Engine.For([SampleRoles.Sales, SampleRoles.Viewer]), Engine.For(user));
    }

    // ----------------------------------------------------------------- custom roles (object/member semantics)

    private static readonly SecurityEngine Custom = new(Registry,
    [
        RoleDefinition.Create("OwnRead").AllowObjects(Product.EntityId, Crit.IsCurrentUser(Product.Fields.OwnerId), Read | Delete).Build(),
        RoleDefinition.Create("ActiveRead").AllowObjects(Product.EntityId, Crit.Eq(Product.Fields.Status, Operand.Of("Active")), Read).Build(),
        RoleDefinition.Create("NoDiscontinued").Allow(Product.EntityId, Read)
            .DenyObjects(Product.EntityId, Crit.Eq(Product.Fields.Status, Operand.Of("Discontinued")), Read).Build(),
        RoleDefinition.Create("NameOnly").AllowMembers(Product.EntityId, Read, Product.Fields.Name).Build(),
        RoleDefinition.Create("NoProducts", PermissionPolicy.AllowAllByDefault).Deny(Product.EntityId, Read).Build(),
        RoleDefinition.Create("ReadAll", PermissionPolicy.ReadOnlyAllByDefault).Build(),
    ]);

    [Fact]
    public void ObjectAllow_GrantsMatchingObjects_OrAcrossRoles()
    {
        var own = Custom.For(["OwnRead"]).For(Product.Descriptor);
        Assert.True(own.CanRead);
        Assert.True(own.CanDelete);
        Assert.False(own.CanWrite);
        Assert.Equal("""{"field":"OwnerId","op":"eq","var":"currentUserId"}""", Json(own.ReadPredicate));
        Assert.True(own.CanReadMember(Product.Fields.Cost));
        var union = Custom.For(["OwnRead", "ActiveRead"]).For(Product.Descriptor);
        // Roles are combined in ordinal name order (ActiveRead, OwnRead), so the predicate is deterministic.
        Assert.Equal("""{"or":[{"field":"Status","op":"eq","value":"Active"},{"field":"OwnerId","op":"eq","var":"currentUserId"}]}""", Json(union.ReadPredicate));
    }

    [Fact]
    public void ObjectDeny_WinsOverTypeAndObjectAllows()
    {
        var p = Custom.For(["NoDiscontinued", "OwnRead"]).For(Product.Descriptor);
        Assert.Equal("""{"not":{"field":"Status","op":"eq","value":"Discontinued"}}""", Json(p.ReadPredicate));
        var both = Custom.For(["ActiveRead", "NoDiscontinued"]).For(Product.Descriptor);
        Assert.Equal("""{"not":{"field":"Status","op":"eq","value":"Discontinued"}}""", Json(both.ReadPredicate));
    }

    [Fact]
    public void MemberOnlyAllow_RestrictsToAllowedMembers()
    {
        var p = Custom.For(["NameOnly"]).For(Product.Descriptor);
        Assert.True(p.CanRead);
        Assert.Same(ConstantNode.True, p.ReadPredicate);
        Assert.Equal(["Id", "Name"], Product.Descriptor.Members.Where(m => p.CanReadMember(m.Index)).Select(m => m.Name));
        // A type-level allow from another role restores full member access (member allows only extend).
        var withReadAll = Custom.For(["NameOnly", "ReadAll"]).For(Product.Descriptor);
        Assert.True(withReadAll.CanReadMember(Product.Fields.Price));
    }

    [Fact]
    public void TypeDeny_InSameRole_BeatsPolicy()
    {
        var p = Custom.For(["NoProducts"]);
        Assert.False(p.For(Product.Descriptor).CanRead);
        Assert.True(p.For(Product.Descriptor).CanWrite);
        Assert.True(p.For(Category.Descriptor).CanRead);
        Assert.False(Custom.For(["NoProducts", "OwnRead"]).For(Product.Descriptor).CanRead);
    }

    [Theory]
    [InlineData("unknown-entity")]
    [InlineData("unknown-member")]
    [InlineData("unknown-field")]
    [InlineData("bad-operand")]
    [InlineData("bad-object-ops")]
    [InlineData("bad-member-ops")]
    [InlineData("duplicate")]
    public void InvalidRoleDefinitions_FailFast(string kind)
    {
        RoleDefinition[] roles = kind switch
        {
            "unknown-entity" => [RoleDefinition.Create("x").Allow("Inventory.Nope", Read).Build()],
            "unknown-member" => [RoleDefinition.Create("x").DenyMembers(Product.EntityId, Read, "Nope").Build()],
            "unknown-field" => [RoleDefinition.Create("x").AllowObjects(Product.EntityId, Crit.IsCurrentUser("Nope"), Read).Build()],
            "bad-operand" => [RoleDefinition.Create("x").AllowObjects(Product.EntityId, Crit.IsCurrentUser(Product.Fields.Name), Read).Build()],
            "bad-object-ops" => [RoleDefinition.Create("x").AllowObjects(Product.EntityId, Crit.True, Create).Build()],
            "bad-member-ops" => [RoleDefinition.Create("x").AllowMembers(Product.EntityId, Delete, Product.Fields.Name).Build()],
            _ => [RoleDefinition.Create("x").Build(), RoleDefinition.Create("x").Build()],
        };
        Assert.Throws<InvalidOperationException>(() => new SecurityEngine(Registry, roles));
    }

    // ----------------------------------------------------------------- the role matrix (SecurityMatrix, administrative tools)

    private static MatrixCell MatrixCell(string role, EntityDescriptor e) =>
        SecurityMatrix.Build(Engine).Cells.Single(c => c.Role == role && c.EntityId == e.Id);

    private static string Cells(MatrixCell c) => $"{c.Read}/{c.Write}/{c.Create}/{c.Delete}/{c.Navigate}/{c.History}/{c.Export}";

    [Fact]
    public void Matrix_CellsPerRole()
    {
        var matrix = SecurityMatrix.Build(Engine);
        Assert.Equal(Engine.RoleNames.Order(StringComparer.Ordinal), matrix.Roles);
        Assert.Equal(matrix.Roles.Count * Registry.Entities.Count, matrix.Cells.Count);
        Assert.Equal("allow/allow/allow/allow/allow/allow/allow", Cells(MatrixCell(SampleRoles.Administrator, Product.Descriptor)));
        var sales = MatrixCell(SampleRoles.Sales, Product.Descriptor);
        Assert.Equal("allow/criteria/allow/none/allow/allow/allow", Cells(sales));
        Assert.Equal([Product.Fields.Cost], sales.MemberDenies);
        Assert.Equal([Product.EntityId + "." + nameof(ProductActions.AdjustPrice)], sales.DeniedActions);
        Assert.Equal("criteria/criteria/allow/none/allow/allow/allow", Cells(MatrixCell(SampleRoles.SalesRep, Product.Descriptor)));
        Assert.Equal("deny/na/none/na/allow/na/na", Cells(MatrixCell(SampleRoles.Viewer, SensorReading.Descriptor)));
        Assert.Equal("allow/none/none/none/allow/deny/allow", Cells(MatrixCell(SampleRoles.Viewer, PurchaseOrder.Descriptor)));
        Assert.Equal("allow/none/none/none/allow/allow/deny", Cells(MatrixCell(SampleRoles.Viewer, Product.Descriptor)));
        Assert.Equal("allow/none/none/none/allow/na/allow", Cells(MatrixCell(SampleRoles.Viewer, Category.Descriptor)));
        Assert.Empty(MatrixCell(SampleRoles.Sales, Device.Descriptor).MemberDenies);   // unreadable type: no member list
    }

    [Fact]
    public void Matrix_CombinedRow_MergesLikeEnforcement()
    {
        var combined = SecurityMatrix.Combine(Engine, [SampleRoles.Viewer, "Ghost", SampleRoles.Sales]);
        Assert.Equal(Registry.Entities.Count, combined.Count);
        var product = combined.Single(c => c.EntityId == Product.EntityId);
        Assert.Equal("Sales+Viewer", product.Role);
        // Viewer's export deny wins over Sales; Cost stays unreadable (both roles deny it).
        Assert.Equal("allow/criteria/allow/none/allow/allow/deny", Cells(product));
        Assert.Equal("deny/na/none/na/allow/na/na", Cells(combined.Single(c => c.EntityId == SensorReading.EntityId)));
        Assert.Equal("allowExcept", SecurityMatrix.Map(new ExplainDecision("conditional", "typeAllowExceptObjects", [], "")));
        Assert.Equal("members", SecurityMatrix.Map(new ExplainDecision("allowed", "memberOnly", [], "")));
    }
}
