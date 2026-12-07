using Keel.Security;
using static Keel.Security.Operations;

namespace Keel.Integration.Tests;

/// <summary>
/// Extra roles registered in the test host (<c>KeelOptions.AdditionalRoles</c>) to reach permission shapes the sample roles
/// do not have: no access to a reference target, a reference target restricted by object criteria, object-only read
/// (row-level filtering that groups/counts must respect) and a member write deny.
/// </summary>
public static class TestRoles
{
    /// <summary>Products readable; Category not readable at all (reference display must be hidden, lookup 403).</summary>
    public const string CategoryBlind = "TestCategoryBlind";

    /// <summary>Products readable; only categories with <see cref="PublicCategoryCode"/> are readable (object criteria).</summary>
    public const string PublicCatalog = "TestPublicCatalog";

    /// <summary>Only own products readable and writable (object criteria, no type-level read); Cost hidden.</summary>
    public const string OwnProducts = "TestOwnProducts";

    /// <summary>Locations (a tree) readable, writable and navigable only at and under the nodes the current user manages
    /// (<c>isDescendantOf</c> with a <c>where</c> anchor, orSelf); creatable. Everything above or beside is invisible.</summary>
    public const string TreeBranch = "TestTreeBranch";

    /// <summary>Like <see cref="TreeBranch"/> but read-only and strictly below the managed nodes (the anchor itself is hidden).</summary>
    public const string TreeBelow = "TestTreeBelow";

    /// <summary>Products readable, writable and creatable, but Price may not be written (member write deny).</summary>
    public const string Clerk = "TestClerk";

    /// <summary>Products fully editable and creatable; only categories with <see cref="PublicCategoryCode"/> readable — references
    /// to other categories must fail exactly like missing ones (no existence oracle through foreign keys).</summary>
    public const string CatalogClerk = "TestCatalogClerk";

    /// <summary>Type-level Product Read/Write/Create with an object Write deny on discontinued products.</summary>
    public const string NoDiscontinued = "TestNoDiscontinued";

    /// <summary>Products and categories readable, except products in a "TOO" category (object Read deny over a nullable
    /// reference path): products WITHOUT a category must stay visible (a deny hides only objects it is TRUE for).</summary>
    public const string NoToolsProducts = "TestNoToolsProducts";

    /// <summary>Stock movements fully editable; products readable and writable except Stock (member write deny): stock changes made by
    /// <c>StockMovementLogic</c> are trusted, the same change in a request body is not.</summary>
    public const string StockClerk = "TestStockClerk";

    /// <summary>Stock movements fully editable, products not readable: the movement logic cannot see the product and vetoes deletes.</summary>
    public const string StockBlind = "TestStockBlind";

    /// <summary>Products readable only, but the Activate action explicitly allowed: AllowAction grants no data access.</summary>
    public const string Activator = "TestActivator";

    /// <summary>Products editable; only stock movements with a positive quantity are readable (child read predicate of collections).</summary>
    public const string InboundOnly = "TestInboundOnly";

    /// <summary>Products readable and writable; only tags whose Color is "green" are readable (link targets restricted).</summary>
    public const string GreenTags = "TestGreenTags";

    /// <summary>Purchase orders and their lines editable, but the line UnitPrice may not be written (member write deny on parts).</summary>
    public const string LineClerk = "TestLineClerk";

    /// <summary>Purchase orders fully editable, lines readable / writable / creatable but not deletable (cascade must be refused).</summary>
    public const string NoLineDelete = "TestNoLineDelete";

    /// <summary>Categories fully editable, products readable only (set null on products must be refused).</summary>
    public const string CategoryOnly = "TestCategoryOnly";

    /// <summary>Products fully editable, stock movements invisible (restrict message must not name them).</summary>
    public const string ProductsOnly = "TestProductsOnly";

    /// <summary>Inspections fully editable, but the inherited ([EntityBase]) CreatedBy is unreadable and Remarks unwritable.</summary>
    public const string AuditBlind = "TestAuditBlind";

    /// <summary>Products fully editable, but the PhotoId file member is unreadable (its download must be the same 404 as a missing one).</summary>
    public const string PhotoBlind = "TestPhotoBlind";

    /// <summary>Products fully editable, but their attachments denied (<c>DenyAttachments</c>): every attachment route is a 404.</summary>
    public const string AttachmentsBlind = "TestAttachmentsBlind";

    /// <summary>Administrative, plus <c>AllowSetState</c> on purchase orders: may PATCH the state member directly (bypassing transitions).</summary>
    public const string StateAdmin = "TestStateAdmin";

    /// <summary>Products and categories readable, but neither Cost nor the logic-maintained UpdatedAt stamp: a Cost-only change must
    /// not reach this role's event stream (member-change oracle, design 5b §5.3).</summary>
    public const string StampBlind = "TestStampBlind";

    /// <summary>Purchase orders readable; writable only when their Note is "mine" (transitions need writable targets).</summary>
    public const string OwnOrders = "TestOwnOrders";

    /// <summary>Purchase orders editable, but Status unreadable: no state machine meta, transitions are plain actions.</summary>
    public const string StateBlind = "TestStateBlind";

    /// <summary>Products readable, writable and deletable except those in a <see cref="SecretCode"/> category — which this role
    /// cannot read either. The deny is a permission predicate over a reference path to an unreadable
    /// target: it must be evaluated over the TRUE category, not over the caller's (NULL) view of it.</summary>
    public const string SecretDeny = "TestSecretDeny";

    /// <summary>Products readable; stock movements readable except those in a <see cref="SecretCode"/> warehouse, which is unreadable
    /// (element read predicate over an unreadable reference: collection queries, collection criteria and <c>$counts</c>).</summary>
    public const string SecretMovements = "TestSecretMovements";

    /// <summary>The <see cref="SecretDeny"/> product deny without any Category read: the deny must still hide SEC products.</summary>
    public const string BlindDeny = "TestBlindDeny";

    /// <summary>Products granted where <c>Category.Code</c> is NULL (no category, or a category without code); SEC categories are
    /// unreadable. An allow over an unreadable target must not widen to the products of that target.</summary>
    public const string NullCodeAllow = "TestNullCodeAllow";

    /// <summary>Products readable only in a <see cref="SecretCode"/> category, which the role cannot read: permission criteria are
    /// evaluated over true data, so exactly the SEC products are readable (their Category display stays hidden).</summary>
    public const string SecretAllow = "TestSecretAllow";

    /// <summary>Products and stock movements readable, but the movement's ProductId is unreadable: the Movements collection of a product
    /// would reveal it (collection queries, collection criteria, <c>$counts</c>, meta and views must all hide it).</summary>
    public const string MovementOwnerBlind = "TestMovementOwnerBlind";

    /// <summary>Purchase orders readable; only lines with Quantity &lt; 100 readable (object criteria on a part entity): the order's
    /// history must not show the other lines' entries.</summary>
    public const string SmallLines = "TestSmallLines";

    /// <summary>Purchase orders and lines readable, but the lines' history denied (<c>DenyHistory</c> on the part entity).</summary>
    public const string LineHistoryDenied = "TestLineHistoryDenied";

    /// <summary>Only own products readable (object criteria), but type-level Write: an update must not move a product out of the
    /// caller's read scope (handing it to another owner), exactly like a create with the same values is refused.</summary>
    public const string ReadOwnWriteAll = "TestReadOwnWriteAll";

    /// <summary>Administrative, but product history denied (deny wins over administrative — also when viewing as other roles).</summary>
    public const string AdminNoProductHistory = "TestAdminNoProductHistory";

    /// <summary>Full product access, but <c>DenyImport</c> (import is a capability; deny wins).</summary>
    public const string NoImport = "TestNoImport";

    /// <summary>Full product access, but <c>DenyBulkEdit</c> (bulk edit / delete is a capability; deny wins).</summary>
    public const string NoBulkEdit = "TestNoBulkEdit";

    /// <summary>Administrative, but <c>DenySettings</c>: may not change the organization's default settings (deny wins).</summary>
    public const string NoSettings = "TestNoSettings";

    /// <summary>Not administrative, but <c>AllowUserAdmin()</c>: administers the tenant's users within the escalation rules.</summary>
    public const string UserAdmin = "TestUserAdmin";

    /// <summary>Administrative, but <c>DenyUserAdmin()</c>: may not administer users (deny wins).</summary>
    public const string AdminNoUsers = "TestAdminNoUsers";

    /// <summary>No data access, but <c>AllowSettings</c>: may change the organization's default settings and locks.</summary>
    public const string SettingsEditor = "TestSettingsEditor";

    /// <summary>Category / warehouse code hidden by the reference-path permission roles.</summary>
    public const string SecretCode = "SEC";

    /// <summary>Seeded tenant categories use the first three letters of their name as code ("Tools" ⇒ "TOO").</summary>
    public const string PublicCategoryCode = "TOO";

    /// <summary>Sensor readings readable except those of <see cref="HiddenDevice"/> (telemetry object Read deny) and the Quality member.</summary>
    public const string TrendWatcher = "TestTrendWatcher";

    /// <summary>Everything allowed (AllowAllByDefault), but the LowStock alarm rule hidden (<c>DenyAlarm</c>).</summary>
    public const string NoLowStockAlarm = "TestNoLowStockAlarm";

    /// <summary>Administrative, but <c>DenyAlarms()</c>: sees alarms, may not acknowledge, shelve or comment them (deny wins).</summary>
    public const string AlarmMuted = "TestAlarmMuted";

    /// <summary>Only own products readable (no Cost), plus <c>AllowAlarms()</c>: handles the alarms of own products only.</summary>
    public const string OwnAlarmHandler = "TestOwnAlarmHandler";

    /// <summary>
    /// Time series of devices: only devices not named <see cref="HiddenDeviceName"/> are readable (object rule), the Humidity series is denied
    /// like a member, and readings with Quality 13 are hidden (telemetry object rule) — they must not shape any bucket or latest value.
    /// </summary>
    public const string SeriesWatcher = "TestSeriesWatcher";

    public const string HiddenDeviceName = "Hidden device";

    /// <summary>The device whose readings <see cref="TrendWatcher"/> cannot read.</summary>
    public static readonly Guid HiddenDevice = Guid.Parse("0d0d0d0d-0000-4000-8000-00000000d1d1");

    /// <summary>Products and categories readable, but the product's CategoryId member hidden: the category relation is not traversable.</summary>
    public const string CategoryMemberBlind = "TestCategoryMemberBlind";

    public static IReadOnlyList<RoleDefinition> All { get; } =
    [
        .. ControllerTestRoles.All,
        RoleDefinition.Create(CategoryMemberBlind, PermissionPolicy.DenyAllByDefault)
            .Allow(Product.EntityId, Read | Navigate)
            .Allow(Category.EntityId, Read | Navigate)
            .DenyMembers(Product.EntityId, Read, Product.Fields.CategoryId)
            .Build(),

        RoleDefinition.Create(CategoryBlind)
            .Allow(Product.EntityId, Read | Navigate)
            .Build(),

        RoleDefinition.Create(PublicCatalog)
            .Allow(Product.EntityId, Read | Navigate)
            .AllowObjects(Category.EntityId, Crit.Eq(Category.Fields.Code, Operand.Of(PublicCategoryCode)), Read)
            .Build(),

        RoleDefinition.Create(OwnProducts)
            .AllowObjects(Product.EntityId, Crit.IsCurrentUser(Product.Fields.OwnerId), Read | Write)
            .Allow(Category.EntityId, Read)
            .DenyMembers(Product.EntityId, Read, Product.Fields.Cost)
            .Build(),

        RoleDefinition.Create(CatalogClerk)
            .Allow(Product.EntityId, Read | Write | Create | Navigate)
            .AllowObjects(Category.EntityId, Crit.Eq(Category.Fields.Code, Operand.Of(PublicCategoryCode)), Read)
            .Allow(Warehouse.EntityId, Read)
            .Build(),

        RoleDefinition.Create(NoDiscontinued)
            .Allow(Product.EntityId, Read | Write | Create)
            .DenyObjects(Product.EntityId, Crit.Eq(Product.Fields.Status, Operand.Of(ProductStatus.Discontinued.ToString())), Write)
            .Build(),

        RoleDefinition.Create(NoToolsProducts)
            .Allow(Product.EntityId, Read | Navigate)
            .Allow(Category.EntityId, Read)
            .DenyObjects(Product.EntityId, Crit.Eq("Category." + Category.Fields.Code, Operand.Of(PublicCategoryCode)), Read)
            .Build(),

        RoleDefinition.Create(NoImport)
            .Allow(Product.EntityId, Read | Write | Create | Navigate)
            .DenyImport(Product.EntityId)
            .Build(),

        RoleDefinition.Create(NoBulkEdit)
            .Allow(Product.EntityId, CRUD | Navigate)
            .DenyBulkEdit(Product.EntityId)
            .Build(),

        RoleDefinition.Create(Clerk)
            .Allow(Product.EntityId, Read | Write | Create | Navigate)
            .Allow(Category.EntityId, Read)
            .DenyMembers(Product.EntityId, Write, Product.Fields.Price)
            .Build(),

        RoleDefinition.Create(StockClerk)
            .Allow(StockMovement.EntityId, Read | Write | Create | Delete)
            .Allow(Product.EntityId, Read | Write)
            .Allow(Warehouse.EntityId, Read)
            .DenyMembers(Product.EntityId, Write, Product.Fields.Stock)
            .Build(),

        RoleDefinition.Create(StockBlind)
            .Allow(StockMovement.EntityId, Read | Write | Create | Delete)
            .Allow(Warehouse.EntityId, Read)
            .Build(),

        RoleDefinition.Create(InboundOnly, PermissionPolicy.DenyAllByDefault)
            .Allow(Product.EntityId, Read | Write | Navigate)
            .AllowObjects(StockMovement.EntityId, Crit.Gt(nameof(StockMovement.Quantity), Operand.Of(0)), Read)
            .Allow(Warehouse.EntityId, Read)
            .Build(),

        RoleDefinition.Create(GreenTags, PermissionPolicy.DenyAllByDefault)
            .Allow(Product.EntityId, Read | Write)
            .AllowObjects(Tag.EntityId, Crit.Eq(nameof(Tag.Color), Operand.Of("green")), Read)
            .Build(),

        RoleDefinition.Create(LineClerk, PermissionPolicy.DenyAllByDefault)
            .Allow(PurchaseOrder.EntityId, CRUD)
            .AllowAggregated(PurchaseOrder.Collections.Lines, CRUD)
            .DenyMembers(PurchaseOrderLine.EntityId, Write, nameof(PurchaseOrderLine.UnitPrice))
            .Allow(Product.EntityId, Read)
            .Allow(Supplier.EntityId, Read)
            .Build(),

        RoleDefinition.Create(NoLineDelete, PermissionPolicy.DenyAllByDefault)
            .Allow(PurchaseOrder.EntityId, CRUD)
            .AllowAggregated(PurchaseOrder.Collections.Lines, Read | Write | Create)
            .Allow(Product.EntityId, Read)
            .Allow(Supplier.EntityId, Read)
            .Build(),

        RoleDefinition.Create(CategoryOnly, PermissionPolicy.DenyAllByDefault)
            .Allow(Category.EntityId, CRUD)
            .Allow(Product.EntityId, Read)
            .Build(),

        RoleDefinition.Create(ProductsOnly, PermissionPolicy.DenyAllByDefault)
            .Allow(Product.EntityId, CRUD)
            .Allow(Category.EntityId, Read)
            .Build(),

        RoleDefinition.Create(AuditBlind, PermissionPolicy.DenyAllByDefault)
            .Allow(Inspection.EntityId, CRUD | Navigate)
            .Allow(Warehouse.EntityId, Read)
            .DenyMembers(Inspection.EntityId, Read, Inspection.Fields.CreatedBy)
            .DenyMembers(Inspection.EntityId, Write, Inspection.Fields.Remarks)
            .Build(),

        RoleDefinition.Create(PhotoBlind, PermissionPolicy.DenyAllByDefault)
            .Allow(Product.EntityId, CRUD | Navigate)
            .Allow(Category.EntityId, Read)
            .DenyMembers(Product.EntityId, Read, Product.Fields.PhotoId)
            .Build(),

        RoleDefinition.Create(AttachmentsBlind, PermissionPolicy.DenyAllByDefault)
            .Allow(Product.EntityId, CRUD | Navigate)
            .Allow(Category.EntityId, Read)
            .DenyAttachments(Product.EntityId)
            .Build(),

        RoleDefinition.Create(Activator, PermissionPolicy.DenyAllByDefault)
            .Allow(Product.EntityId, Read)
            .AllowAction(Product.EntityId + "." + nameof(ProductActions.Activate))
            .Build(),

        RoleDefinition.Create(StateBlind, PermissionPolicy.DenyAllByDefault)
            .Allow(PurchaseOrder.EntityId, Read | Write | Navigate)
            .DenyMembers(PurchaseOrder.EntityId, Read, PurchaseOrder.Fields.Status)
            .Build(),

        RoleDefinition.Create(StampBlind, PermissionPolicy.DenyAllByDefault)
            .Allow(Product.EntityId, Read | Navigate)
            .Allow(Category.EntityId, Read)
            .DenyMembers(Product.EntityId, Read, Product.Fields.Cost, Product.Fields.UpdatedAt)
            .Build(),

        RoleDefinition.Create(AdminNoProductHistory).Administrative().DenyHistory(Product.EntityId).Build(),

        RoleDefinition.Create(NoSettings).Administrative().DenySettings().Build(),

        RoleDefinition.Create(SettingsEditor).AllowSettings().Build(),

        RoleDefinition.Create(UserAdmin).AllowUserAdmin().Build(),

        RoleDefinition.Create(AdminNoUsers).Administrative().DenyUserAdmin().Build(),

        RoleDefinition.Create(StateAdmin).Administrative().AllowSetState(PurchaseOrder.EntityId).Build(),

        RoleDefinition.Create(SecretDeny, PermissionPolicy.DenyAllByDefault)
            .Allow(Product.EntityId, CRUD | Navigate)
            .DenyObjects(Product.EntityId, Crit.Eq("Category." + Category.Fields.Code, Operand.Of(SecretCode)), Read | Write | Delete)
            .Allow(Category.EntityId, Read)
            .DenyObjects(Category.EntityId, Crit.Eq(Category.Fields.Code, Operand.Of(SecretCode)), Read)
            .Allow(Tag.EntityId, Read)
            .AllowHistory(Product.EntityId)
            .Build(),

        RoleDefinition.Create(SecretMovements, PermissionPolicy.DenyAllByDefault)
            .Allow(Product.EntityId, Read | Navigate)
            .Allow(Warehouse.EntityId, Read)
            .DenyObjects(Warehouse.EntityId, Crit.Eq(nameof(Warehouse.Code), Operand.Of(SecretCode)), Read)
            .Allow(StockMovement.EntityId, Read | Navigate)
            .DenyObjects(StockMovement.EntityId, Crit.Eq("Warehouse." + nameof(Warehouse.Code), Operand.Of(SecretCode)), Read)
            .Build(),

        RoleDefinition.Create(BlindDeny, PermissionPolicy.DenyAllByDefault)
            .Allow(Product.EntityId, CRUD | Navigate)
            .DenyObjects(Product.EntityId, Crit.Eq("Category." + Category.Fields.Code, Operand.Of(SecretCode)), Read | Write | Delete)
            .AllowHistory(Product.EntityId)
            .Build(),

        RoleDefinition.Create(NullCodeAllow, PermissionPolicy.DenyAllByDefault)
            .Allow(Product.EntityId, Create)
            .AllowObjects(Product.EntityId, Crit.IsNull("Category." + Category.Fields.Code), Read | Write | Delete)
            .Allow(Category.EntityId, Read)
            .DenyObjects(Category.EntityId, Crit.Eq(Category.Fields.Code, Operand.Of(SecretCode)), Read)
            .Build(),

        RoleDefinition.Create(SecretAllow, PermissionPolicy.DenyAllByDefault)
            .AllowObjects(Product.EntityId, Crit.Eq("Category." + Category.Fields.Code, Operand.Of(SecretCode)), Read)
            .Allow(Category.EntityId, Read)
            .DenyObjects(Category.EntityId, Crit.Eq(Category.Fields.Code, Operand.Of(SecretCode)), Read)
            .Build(),

        RoleDefinition.Create(MovementOwnerBlind, PermissionPolicy.DenyAllByDefault)
            .Allow(Product.EntityId, Read | Navigate)
            .Allow(StockMovement.EntityId, Read | Navigate)
            .DenyMembers(StockMovement.EntityId, Read, nameof(StockMovement.ProductId))
            .Allow(Warehouse.EntityId, Read)
            .Build(),

        RoleDefinition.Create(SmallLines, PermissionPolicy.DenyAllByDefault)
            .Allow(PurchaseOrder.EntityId, Read | Navigate)
            .AllowObjects(PurchaseOrderLine.EntityId, Crit.Lt(nameof(PurchaseOrderLine.Quantity), Operand.Of(100)), Read)
            .Allow(Product.EntityId, Read)
            .Allow(Supplier.EntityId, Read)
            .Build(),

        RoleDefinition.Create(LineHistoryDenied, PermissionPolicy.DenyAllByDefault)
            .Allow(PurchaseOrder.EntityId, Read | Navigate)
            .Allow(PurchaseOrderLine.EntityId, Read)
            .DenyHistory(PurchaseOrderLine.EntityId)
            .Allow(Product.EntityId, Read)
            .Allow(Supplier.EntityId, Read)
            .Build(),

        RoleDefinition.Create(ReadOwnWriteAll, PermissionPolicy.DenyAllByDefault)
            .AllowObjects(Product.EntityId, Crit.IsCurrentUser(Product.Fields.OwnerId), Read)
            .Allow(Product.EntityId, Write | Create)
            .Allow(Category.EntityId, Read)
            .Build(),

        RoleDefinition.Create(OwnOrders, PermissionPolicy.DenyAllByDefault)
            .Allow(PurchaseOrder.EntityId, Read | Navigate)
            .AllowObjects(PurchaseOrder.EntityId, Crit.Eq(PurchaseOrder.Fields.Note, Operand.Of("mine")), Write)
            .Allow(PurchaseOrderLine.EntityId, Read)
            .Build(),

        RoleDefinition.Create(TreeBranch, PermissionPolicy.DenyAllByDefault)
            .AllowObjects(Location.EntityId, Crit.IsDescendantOf(Crit.IsCurrentUser(Location.Fields.ManagerId), orSelf: true), Read | Write)
            .Allow(Location.EntityId, Navigate)
            .Allow(Location.EntityId, Create)
            .Build(),

        RoleDefinition.Create(TreeBelow, PermissionPolicy.DenyAllByDefault)
            .AllowObjects(Location.EntityId, Crit.IsDescendantOf(Crit.IsCurrentUser(Location.Fields.ManagerId)), Read)
            .Allow(Location.EntityId, Navigate)
            .Build(),

        RoleDefinition.Create(NoLowStockAlarm, PermissionPolicy.AllowAllByDefault)
            .DenyAlarm(Product.EntityId + ".LowStock")
            .Build(),

        RoleDefinition.Create(AlarmMuted).Administrative()
            .DenyAlarms()
            .Build(),

        RoleDefinition.Create(OwnAlarmHandler, PermissionPolicy.DenyAllByDefault)
            .AllowObjects(Product.EntityId, Crit.IsCurrentUser(Product.Fields.OwnerId), Read)
            .DenyMembers(Product.EntityId, Read, Product.Fields.Cost)
            .AllowAlarms()
            .Build(),

        RoleDefinition.Create(SeriesWatcher, PermissionPolicy.DenyAllByDefault)
            .Allow(Device.EntityId, Read | Navigate)
            .DenyObjects(Device.EntityId, Crit.Eq(Device.Fields.Name, Operand.Of(HiddenDeviceName)), Read)
            .DenyMembers(Device.EntityId, Read, "Humidity")
            .Allow(SensorReading.EntityId, Read | Navigate)
            .DenyObjects(SensorReading.EntityId, Crit.Eq(SensorReading.Fields.Quality, Operand.Of(13)), Read)
            .Build(),

        RoleDefinition.Create(TrendWatcher, PermissionPolicy.DenyAllByDefault)
            .Allow(Device.EntityId, Read | Navigate)
            .Allow(SensorReading.EntityId, Read | Navigate)
            .DenyObjects(SensorReading.EntityId, Crit.Eq(SensorReading.Fields.DeviceId, Operand.Of(HiddenDevice)), Read)
            .DenyMembers(SensorReading.EntityId, Read, SensorReading.Fields.Quality)
            .Build(),
    ];
}
