using Keel;
using Keel.Criteria;
using Keel.Logic;
using Keel.Security;
using static Keel.Security.Operations;

namespace DemoCenter.Module;

/// <summary>Roles of the demo personas. One region per role, so a feature page shows just the role it is about.</summary>
public static class DemoRoles
{
    public const string Administrator = "Administrator";
    public const string Manager = "Manager";
    public const string Clerk = "Clerk";
    public const string SalesRep = "SalesRep";
    public const string Viewer = "Viewer";
    public const string NoDelete = "NoDelete";
    public const string PlantManager = "PlantManager";
    public const string LineGuest = "LineGuest";

    [KeelRoles]
    public static IEnumerable<RoleDefinition> Roles() =>
    [
        #region demo:administrator
        // Administrative: every entity, member, object and action (a DenyAction in another role still wins).
        RoleDefinition.Create(Administrator).Administrative().Assignable().Build(),
        #endregion

        #region demo:manager
        // Allow everything that is not denied explicitly. App actions are deny-by-default even here: they are allowed one by one.
        RoleDefinition.Create(Manager, PermissionPolicy.AllowAllByDefault).Assignable()
            .AllowAction(DemoAppActions.RecalculateKpisId)
            // Runtime dashboards: build them (explicit, needed once Keel:Dashboards:RequireCapability is on) and share them with roles or
            // the whole organization (otherwise only organization-settings editors share).
            .AllowDashboards()
            .AllowShareDashboards()
            .Build(),
        #endregion

        #region demo:clerk
        // Deny everything that is not granted explicitly.
        RoleDefinition.Create(Clerk, PermissionPolicy.DenyAllByDefault).Assignable()
            .Allow(Ticket.EntityId, CRUD | Navigate)
            .Allow(LeaveRequest.EntityId, Read | Write | Create | Navigate)
            .Allow(Employee.EntityId, Read)
            // Only managers decide on leave requests: the transitions disappear from meta and $actions.
            .DenyAction(StateMachineIds.Transition(LeaveRequest.EntityId, LeaveRequest.Fields.Status, "Approve"))
            .DenyAction(StateMachineIds.Transition(LeaveRequest.EntityId, LeaveRequest.Fields.Status, "Reject"))
            .Allow(Invoice.EntityId, CRUD | Navigate)
            .Allow(Customer.EntityId, Read)
            // Aggregated parts do not inherit the owner's permissions.
            .AllowAggregated(Invoice.Collections.Lines, CRUD)
            .Allow(Contract.EntityId, Read | Write | Navigate)
            .DenyMembers(Contract.EntityId, Read, Contract.Fields.Fee)
            // Quote.Number is [AutoNumber]: even with Create/Write the clerk cannot set it.
            .Allow(Quote.EntityId, CRUD | Navigate)
            // Import: products without Price; the Internal category is invisible, so an import cannot resolve it either.
            .Allow(Product.EntityId, Read | Write | Create | Navigate)
            .DenyMembers(Product.EntityId, Write, Product.Fields.Price)
            .Allow(ProductCategory.EntityId, Read)
            .DenyObjects(ProductCategory.EntityId, Crit.Eq(ProductCategory.Fields.Internal, Operand.Of(true)), Read)
            .DenyImport(Ticket.EntityId)
            // Bulk edit: issues without Priority, locked issues are read-only; no bulk edit of tickets.
            .Allow(Issue.EntityId, Read | Write | Navigate)
            .DenyMembers(Issue.EntityId, Write, Issue.Fields.Priority)
            .DenyObjects(Issue.EntityId, Crit.Eq(Issue.Fields.Locked, Operand.Of(true)), Write)
            .DenyBulkEdit(Ticket.EntityId)
            // Lockable vehicles and tools: Lock follows Write; every expanded Unlock (Demo.Vehicle.Unlock, Demo.Tool.Unlock) is denied
            // through the group id of the interface action. No app action is allowed: the "Actions" menu stays hidden.
            .Allow(Vehicle.EntityId, CRUD | Navigate)
            .Allow(Tool.EntityId, CRUD | Navigate)
            .DenyAction("Demo.*.Unlock")
            .Build(),
        #endregion

        #region demo:salesrep
        // No type-level Read/Write on documents: only rows matching the object criteria are visible and editable.
        RoleDefinition.Create(SalesRep, PermissionPolicy.DenyAllByDefault).Assignable()
            .Allow(Document.EntityId, Create | Navigate)
            .AllowObjects(Document.EntityId, Crit.IsCurrentUser(Document.Fields.OwnerId), Read | Write | Delete)
            .Build(),
        #endregion

        #region demo:viewer
        // Read-only everywhere, minus a sensitive member, exports, one entity's history and the issues' attachments.
        RoleDefinition.Create(Viewer, PermissionPolicy.ReadOnlyAllByDefault).Assignable()
            .DenyMembers(Employee.EntityId, Read, Employee.Fields.Salary)
            .DenyExport(Order.EntityId)
            .DenyHistory(Contract.EntityId)
            .DenyAttachments(Issue.EntityId)
            // Telemetry member permission: no Pressure in trend charts, series requests or the readings list.
            .DenyMembers(MachineReading.EntityId, Read, MachineReading.Fields.Pressure)
            // Views shared dashboards but builds none: no "New dashboard", no personal copies (a deny in any role wins).
            .DenyDashboards()
            .Build(),
        #endregion

        #region demo:nodelete
        // Combined with Manager (persona "mixed"): the deny wins over the other role's allow.
        RoleDefinition.Create(NoDelete, PermissionPolicy.DenyAllByDefault).Assignable()
            .Deny(Document.EntityId, Delete)
            .DenyObjects(Document.EntityId, Crit.Eq(Document.Fields.Confidential, Operand.Of(true)), Read)
            .Build(),
        #endregion

        #region demo:plantmanager
        // Tree-scoped: the assets the user is responsible for and everything below them. Nodes above or beside are invisible, and
        // the visible subtree's top node is a root of this user's tree (no hidden parent id, caption or child count leaks).
        RoleDefinition.Create(PlantManager, PermissionPolicy.DenyAllByDefault).Assignable()
            .AllowObjects(Asset.EntityId, Crit.IsDescendantOf(Crit.IsCurrentUser(Asset.Fields.ResponsibleId), orSelf: true), Read | Write | Delete)
            .Allow(Asset.EntityId, Create | Navigate)
            // Telemetry object permission (Read only): the Izmir wrapper's readings are filtered out of every series and split key.
            .Allow(MachineReading.EntityId, Read | Navigate)
            .DenyObjects(MachineReading.EntityId, Crit.Eq(MachineReading.Fields.MachineId, Operand.Of(MachineTelemetry.Wrapper.AssetId)), Read)
            // Alarms of her machines: acknowledge, shelve and comment (visibility follows the asset and reading permissions above).
            .AllowAlarms()
            .Build(),
        #endregion

        #region demo:lineguest
        // A read-only visitor of the Bursa plant. The graph is checked per hop: Line 2 is absent and nothing is reached *through* it
        // (its machines are still readable, but not as children of a hidden line); FeedsId is unreadable, so the feeds relation is not
        // offered at all; manuals are not readable, so documentedBy / documents disappear from meta, the Relations tab and the explorer.
        // Time series are members of the machine: the guest reads the signals, but the Power series is denied like a field — absent from
        // meta and the Series panel, and asking for it is the same 400 as an unknown series.
        RoleDefinition.Create(LineGuest, PermissionPolicy.DenyAllByDefault).Assignable()
            .Allow(Facility.EntityId, Read | Navigate)
            .DenyObjects(Facility.EntityId, Crit.Eq(Facility.Fields.Code, Operand.Of("BRS-L2")), Read)
            .Allow(Machine.EntityId, Read | Navigate)
            .DenyMembers(Machine.EntityId, Read, Machine.Fields.FeedsId, "Power")
            .Allow(MachineSignal.EntityId, Read)
            .Build(),
        #endregion
    ];
}
