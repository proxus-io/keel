using Keel.Runtime.Bulk;
using Keel.Security;

namespace Keel.Runtime.Tests;

/// <summary>Bulk edit eligibility and capability: never more than a PATCH body, deny wins, parts and telemetry excluded.</summary>
public sealed class BulkRulesTests
{
    private static EntityDescriptor ProductEntity => Registry.Get(Product.EntityId);
    private static MemberDescriptor M(string name) => ProductEntity.FindMember(name)!;

    [Fact]
    public void Members_KeyReadOnlyFileJsonStateAndAutoNumber_AreNeverEligible()
    {
        foreach (var name in new[] { "Id", "UpdatedAt", "PhotoId", "Attributes" }) Assert.False(BulkRules.IsEligible(Registry, ProductEntity, M(name)));
        foreach (var name in new[] { "Name", "Price", "Stock", "Status", "CategoryId", "ReleasedOn" }) Assert.True(BulkRules.IsEligible(Registry, ProductEntity, M(name)));
        var order = Registry.Get(PurchaseOrder.EntityId);
        foreach (var name in new[] { PurchaseOrder.Fields.Status, PurchaseOrder.Fields.Number, PurchaseOrder.Fields.ReceiptNumber })
            Assert.False(BulkRules.IsEligible(Registry, order, order.FindMember(name)!));
        // Even a role that may set the state directly does not bulk edit it (transitions and guards stay per object).
        var setState = new SecurityEngine(Registry, [.. Roles, RoleDefinition.Create("SetState").Administrative().AllowSetState(PurchaseOrder.EntityId).Build()]);
        Assert.False(BulkRules.CanEditMember(Registry, setState.For(["SetState"]).For(order), order.FindMember(PurchaseOrder.Fields.Status)!));
    }

    [Fact]
    public void Capability_FollowsWriteMasksAndDenies()
    {
        Assert.True(BulkRules.CanBulkEdit(Registry, As(SampleRoles.Manager), ProductEntity));
        Assert.True(BulkRules.CanBulkDelete(Registry, As(SampleRoles.Manager), ProductEntity));
        Assert.False(BulkRules.CanBulkEdit(Registry, As(SampleRoles.Viewer), ProductEntity));
        Assert.True(BulkRules.CanBulkEdit(Registry, As(SampleRoles.Sales), ProductEntity)); // object-level write: rows are checked one by one
        Assert.False(BulkRules.CanBulkDelete(Registry, As(SampleRoles.Sales), ProductEntity));
        Assert.False(BulkRules.CanEditMember(Registry, As(ProductEntity, SampleRoles.Viewer), M("Name")));

        var deny = new SecurityEngine(Registry, [.. Roles, RoleDefinition.Create("NoBulk").Administrative().DenyBulkEdit(Product.EntityId).Build()]);
        Assert.False(BulkRules.CanBulkEdit(Registry, deny.For(["NoBulk"]), ProductEntity)); // deny wins over administrative
        Assert.False(BulkRules.CanBulkDelete(Registry, deny.For(["NoBulk"]), ProductEntity));
        Assert.True(BulkRules.CanBulkEdit(Registry, deny.For(["NoBulk"]), Registry.Get(Category.EntityId)));

        Assert.False(BulkRules.IsBulkEditable(Registry, Registry.Get(PurchaseOrderLine.EntityId))); // aggregated part: edited with its owner
        Assert.False(BulkRules.IsBulkEditable(Registry, Registry.Get(SensorReading.EntityId))); // telemetry
        Assert.False(BulkRules.CanBulkEdit(Registry, As(SampleRoles.Administrator), Registry.Get(SensorReading.EntityId)));
    }
}
