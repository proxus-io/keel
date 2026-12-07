using Keel;
using Keel.Criteria;
using Keel.Logic;
using Keel.Security;
using Sample.Inventory;
using Sample.Telemetry;
using static Keel.Security.Operations;

namespace Sample.Security;

/// <summary>Seed roles of the sample application. Uses generated constants only (no magic strings).</summary>
public static class SampleRoles
{
    public const string Administrator = "Administrator";
    public const string Manager = "Manager";
    public const string Sales = "Sales";
    public const string Viewer = "Viewer";
    public const string TelemetryOperator = "TelemetryOperator";
    public const string SalesRep = "SalesRep";

    [KeelRoles]
    public static IEnumerable<RoleDefinition> Roles() =>
    [
        // Assignable(): user administrators may assign the role in the database (Keel:Users:RoleSource = database | union);
        // administrative roles only by administrators. TelemetryOperator stays with the identity provider.
        RoleDefinition.Create(Administrator).Administrative().Assignable().Build(),

        RoleDefinition.Create(Manager, PermissionPolicy.AllowAllByDefault).Assignable().Build(),

        RoleDefinition.Create(Sales, PermissionPolicy.DenyAllByDefault).Assignable()
            .Allow(Product.EntityId, Read | Navigate | Create)
            .Allow(Category.EntityId, Read | Navigate)
            .DenyMembers(Product.EntityId, Read, Product.Fields.Cost)
            .AllowObjects(Product.EntityId, Crit.IsCurrentUser(Product.Fields.OwnerId), Read | Write)
            .Allow(Customer.EntityId, CRUD | Navigate)
            .Allow(Tag.EntityId, Read | Navigate)
            .Allow(Warehouse.EntityId, Read)
            .Allow(StockMovement.EntityId, Read | Create)
            .Allow(Supplier.EntityId, Read | Navigate)
            .Allow(PurchaseOrder.EntityId, CRUD | Navigate)
            // Aggregated parts do not inherit the owner's permissions: grant the lines explicitly (saved with the order).
            .AllowAggregated(PurchaseOrder.Collections.Lines, CRUD)
            // Actions follow the write permission (Sales may Activate / Discontinue own products); pricing stays with managers.
            .DenyAction(Product.EntityId + "." + nameof(ProductActions.AdjustPrice))
            // Purchase order transitions follow the write permission too; only managers reopen cancelled orders.
            .DenyAction(StateMachineIds.Transition(PurchaseOrder.EntityId, PurchaseOrder.Fields.Status, "Reopen"))
            .Build(),

        RoleDefinition.Create(Viewer, PermissionPolicy.ReadOnlyAllByDefault).Assignable()
            .DenyMembers(Product.EntityId, Read, Product.Fields.Cost)
            .Deny(SensorReading.EntityId, Read)
            // Audit trail: viewers see product history (without Cost), but not who changed purchase orders; no exports.
            .DenyHistory(PurchaseOrder.EntityId)
            .DenyExport(Product.EntityId)
            .Build(),

        // Row-level read filtering demo: no type-level Product Read/Write — only own products are visible and editable,
        // new products must be owned by the creator (insert object-scope check), Cost is never readable.
        RoleDefinition.Create(SalesRep, PermissionPolicy.DenyAllByDefault).Assignable()
            .Allow(Product.EntityId, Create | Navigate)
            .AllowObjects(Product.EntityId, Crit.IsCurrentUser(Product.Fields.OwnerId), Read | Write)
            .DenyMembers(Product.EntityId, Read, Product.Fields.Cost, Product.Fields.SupplierNotes)
            .Allow(Category.EntityId, Read | Navigate)
            .Allow(Tag.EntityId, Read)
            .Build(),

        RoleDefinition.Create(TelemetryOperator, PermissionPolicy.DenyAllByDefault)
            .Allow(Device.EntityId, Read | Navigate)
            .Allow(SensorReading.EntityId, Read | Create | Navigate)
            .Build(),
    ];
}
