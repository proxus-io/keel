using Keel.Criteria;
using Keel.Generated;
using Keel.Metadata;
using Keel.Security;
using Sample.Inventory;
using Sample.Security;
using Sample.Telemetry;

namespace Keel.Generators.Tests;

/// <summary>Runtime assertions over the descriptors generated for the real sample modules (compiled by MSBuild).</summary>
public sealed class SampleModelTests
{
    [Fact]
    public void Product_Descriptor()
    {
        var d = Product.Descriptor;
        Assert.Equal("Inventory.Product", d.Id);
        Assert.Equal(Product.EntityId, d.Id);
        Assert.Equal(("inventory", "product"), (d.Schema, d.Table));
        Assert.Equal(EntityKind.Entity, d.Kind);
        Assert.Equal("Id", d.Key!.Name);
        Assert.True(d.Key.IsKey);
        Assert.Equal("Name", d.Display.Name);

        var cost = d.FindMember(Product.Fields.Cost)!;
        Assert.Equal("cost", cost.Column);
        Assert.Equal(DataType.Decimal, cost.DataType);
        Assert.Equal((18, 4), (cost.Precision, cost.Scale));
        Assert.Equal("Inventory.Product.Cost", cost.Id);

        var category = d.FindMember(Product.Fields.CategoryId)!;
        Assert.Equal("Inventory.Category", category.ReferenceEntityId);
        Assert.Equal("category_id", category.Column);
        Assert.Equal("Category", category.Caption);
        Assert.True(category.IsNullable);
        Assert.False(category.IsRequired);

        var name = d.FindMember(Product.Fields.Name)!;
        Assert.True(name.IsRequired);
        Assert.Equal(200, name.MaxLength);

        var status = d.FindMember(Product.Fields.Status)!;
        Assert.Equal(DataType.Enum, status.DataType);
        Assert.Equal(["Draft", "Active", "Discontinued"], status.EnumValues.Select(v => v.Name));
        Assert.Equal([0L, 1L, 2L], status.EnumValues.Select(v => v.Value));

        Assert.Equal(DataType.Json, d.FindMember(Product.Fields.Attributes)!.DataType);
        Assert.Equal(DataType.Date, d.FindMember(Product.Fields.ReleasedOn)!.DataType);
        Assert.Equal(DataType.DateTime, d.FindMember(Product.Fields.UpdatedAt)!.DataType);
        Assert.Equal(Enumerable.Range(0, d.Members.Count), d.Members.Select(m => m.Index));
    }

    [Fact]
    public void References_AcrossAssemblies()
    {
        Assert.Equal("Inventory.Product", StockMovement.Descriptor.FindMember(StockMovement.Fields.ProductId)!.ReferenceEntityId);
        Assert.True(StockMovement.Descriptor.FindMember(StockMovement.Fields.ProductId)!.IsRequired);
        Assert.Equal("Inventory.Warehouse", Device.Descriptor.FindMember(Device.Fields.WarehouseId)!.ReferenceEntityId);
        Assert.Equal("telemetry", Device.Descriptor.Schema);
    }

    [Fact]
    public void SensorReading_TelemetryDescriptor()
    {
        var d = SensorReading.Descriptor;
        Assert.Equal(EntityKind.Telemetry, d.Kind);
        Assert.Equal(("telemetry", "sensor_reading"), (d.Schema, d.Table));
        Assert.Equal(-1, d.KeyIndex);
        Assert.Null(d.Key);
        Assert.Equal("Timestamp", d.Members[d.TimeIndex].Name);
        Assert.Equal(["DeviceId", "Metric", "Timestamp"], d.OrderBy.Select(i => d.Members[i].Name));
        Assert.Equal(365, d.TtlDays);
        Assert.True(d.FindMember(SensorReading.Fields.Metric)!.LowCardinality);
        Assert.Equal(DataType.Double, d.FindMember(SensorReading.Fields.Value)!.DataType);
    }

    [Fact]
    public void Host_ComposesModulesInDependencyOrder()
    {
        Assert.Equal(["Inventory", "Telemetry", "Security"], KeelModules.All.Select(m => m.Name));
        var registry = new ModelRegistry(KeelModules.All);
        Assert.Equal(18, registry.Entities.Count);
        Assert.Same(Product.Descriptor, registry.Get("Inventory.Product"));
        Assert.Equal(["Telemetry.Device", "Telemetry.SensorReading"],
            KeelModules.All[1].Entities.Select(e => e.Id));
        Assert.Equal(["Inventory", "Telemetry"], KeelModules.All[2].DependsOn);
    }

    [Fact]
    public void Collections_AreGeneratedWithStableIds()
    {
        Assert.Equal(["Movements", "Tags"], Product.Descriptor.Collections.Select(c => c.Name));
        var movements = Product.Descriptor.FindCollection("Movements")!;
        Assert.Equal("Inventory.Product.Movements", movements.Id);
        Assert.Equal(CollectionKind.OneToMany, movements.Kind);
        Assert.Equal("Inventory.StockMovement", movements.ElementEntityId);
        Assert.Equal("ProductId", movements.InverseMember);
        var tags = Product.Descriptor.FindCollection("Tags")!;
        Assert.Equal(CollectionKind.ManyToMany, tags.Kind);
        Assert.Equal(("inventory", "product_tag", "product_id", "tag_id"), (tags.Link!.Schema, tags.Link.Table, tags.Link.OwnerColumn, tags.Link.TargetColumn));
        Assert.Equal(CollectionKind.Aggregated, PurchaseOrder.Descriptor.FindCollection("Lines")!.Kind);
        Assert.Equal("Inventory.PurchaseOrder.Lines", PurchaseOrder.Collections.Lines.Id);
        Assert.Equal(DeleteBehavior.Cascade, PurchaseOrderLine.Descriptor.FindMember("OrderId")!.OnDelete);
        Assert.Equal(DeleteBehavior.SetNull, Product.Descriptor.FindMember("CategoryId")!.OnDelete);
        Assert.Equal(DeleteBehavior.Restrict, StockMovement.Descriptor.FindMember("ProductId")!.OnDelete);
        var registry = new ModelRegistry(KeelModules.All);
        Assert.Contains(registry.ReferencesTo(Product.EntityId), r => r.Entity.Id == "Inventory.PurchaseOrderLine" && r.Member.Name == "ProductId");
    }

    [Fact]
    public void Inspection_InheritsAuditedEntityMembers_BaseFirst()
    {
        var d = Inspection.Descriptor;
        Assert.Equal(["Id", "CreatedAt", "CreatedBy", "ModifiedAt", "Title", "WarehouseId", "Passed", "Remarks", "ReportId"], d.Members.Select(m => m.Name));
        Assert.Equal("Inventory.Inspection.CreatedAt", d.FindMember(Inspection.Fields.CreatedAt)!.Id);
        Assert.Equal("created_at", d.FindMember("CreatedAt")!.Column);
        Assert.True(d.FindMember("CreatedAt")!.ReadOnly);
        Assert.Equal(0, d.KeyIndex);
        Assert.Equal("Title", d.Members[d.DisplayIndex].Name);
        Assert.Equal("Inventory.Warehouse", d.FindMember("WarehouseId")!.ReferenceEntityId);
    }

    [Fact]
    public void Security_RolesFromKeelRolesMethods()
    {
        var roles = KeelModules.All.Single(m => m.Name == "Security").Roles.ToDictionary(r => r.Name);
        Assert.Equal([SampleRoles.Administrator, SampleRoles.Manager, SampleRoles.Sales, SampleRoles.Viewer, SampleRoles.SalesRep,
            SampleRoles.TelemetryOperator], roles.Keys);
        Assert.True(roles[SampleRoles.Administrator].IsAdministrative);
        Assert.Equal(PermissionPolicy.AllowAllByDefault, roles[SampleRoles.Manager].Policy);

        var sales = roles[SampleRoles.Sales].Types.ToDictionary(t => t.EntityId);
        var product = sales[Product.EntityId];
        Assert.Equal(Operations.Read | Operations.Navigate | Operations.Create, product.Allow);
        var memberRule = Assert.Single(product.MemberRules);
        Assert.True(memberRule.Deny);
        Assert.Equal([Product.Fields.Cost], memberRule.Members);
        var objectRule = Assert.Single(product.Objects);
        Assert.Equal(Operations.Read | Operations.Write, objectRule.Operations);
        var compare = Assert.IsType<CompareNode>(objectRule.Criteria);
        Assert.Equal(("OwnerId", CompareOperator.Eq, OperandKind.Variable, CriteriaVariables.CurrentUserId),
            (compare.Field, compare.Operator, compare.Value.Kind, compare.Value.Text));
        Assert.Equal(Operations.CRUD | Operations.Navigate, sales[Customer.EntityId].Allow);

        var viewer = roles[SampleRoles.Viewer];
        Assert.Equal(PermissionPolicy.ReadOnlyAllByDefault, viewer.Policy);
        Assert.Equal(Operations.Read, viewer.Types.Single(t => t.EntityId == SensorReading.EntityId).Deny);

        var rep = roles[SampleRoles.SalesRep].Types.ToDictionary(t => t.EntityId);
        Assert.Equal(PermissionPolicy.DenyAllByDefault, roles[SampleRoles.SalesRep].Policy);
        Assert.Equal(Operations.Create | Operations.Navigate, rep[Product.EntityId].Allow);
        Assert.Equal(Operations.Read | Operations.Write, Assert.Single(rep[Product.EntityId].Objects).Operations);
        Assert.Equal([Product.Fields.Cost, Product.Fields.SupplierNotes], Assert.Single(rep[Product.EntityId].MemberRules).Members);
        Assert.Equal(Operations.Read | Operations.Navigate, rep[Category.EntityId].Allow);

        var op = roles[SampleRoles.TelemetryOperator].Types.ToDictionary(t => t.EntityId);
        Assert.Equal(Operations.Read | Operations.Create | Operations.Navigate, op[SensorReading.EntityId].Allow);
        Assert.Equal(Operations.Read | Operations.Navigate, op[Device.EntityId].Allow);
    }
    [Fact]
    public void Audit_AttributesAreEmittedIntoDescriptors()
    {
        Assert.Equal(AuditMode.On, Product.Descriptor.Audit);
        Assert.Equal(AuditMode.On, PurchaseOrder.Descriptor.Audit);
        Assert.Equal(AuditMode.Inherit, Category.Descriptor.Audit);
        var notes = Product.Descriptor.FindMember(nameof(Product.SupplierNotes))!;
        Assert.True(notes.Sensitive);
        Assert.Equal(MemberAudit.ChangeOnly, notes.Audit);
        Assert.Equal(MemberAudit.None, Product.Descriptor.FindMember(nameof(Product.UpdatedAt))!.Audit);
        Assert.Equal(MemberAudit.Values, Product.Descriptor.FindMember(nameof(Product.Price))!.Audit);
    }

    [Fact]
    public void File_AttributesAreEmittedIntoDescriptors()
    {
        var photo = Product.Descriptor.FindMember(nameof(Product.PhotoId))!;
        Assert.NotNull(photo.File);
        Assert.True(photo.File.Image);
        Assert.Equal(2_000_000, photo.File.MaxBytes);
        Assert.Empty(photo.File.Accept);
        Assert.Equal("image", photo.EditorAlias);
        Assert.Equal("Photo", photo.Caption);
        Assert.True(photo.IsNullable);
        Assert.Null(photo.ReferenceEntityId);

        var report = Inspection.Descriptor.FindMember(nameof(Inspection.ReportId))!;
        Assert.NotNull(report.File);
        Assert.False(report.File.Image);
        Assert.Equal(0, report.File.MaxBytes);
        Assert.Equal("file", report.EditorAlias);
        Assert.Null(Product.Descriptor.FindMember(nameof(Product.Price))!.File);
    }
}
