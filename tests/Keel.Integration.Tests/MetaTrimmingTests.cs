namespace Keel.Integration.Tests;

/// <summary>(10) <c>/api/meta</c> is trimmed per role set: the client never receives metadata it may not use.</summary>
public sealed class MetaTrimmingTests(KeelStack stack)
{
    private static async Task<JsonElement> Meta(HttpClient client) => await (await client.GetAsync("/api/meta")).Json();

    private static List<JsonElement> Entities(JsonElement meta) => [.. meta.GetProperty("entities").EnumerateArray()];

    private static JsonElement Entity(JsonElement meta, string id) => Entities(meta).Single(e => e.GetProperty("id").GetString() == id);

    private static List<string> NavigationIds(JsonElement meta) =>
        [.. meta.GetProperty("navigation").EnumerateArray().SelectMany(g => g.GetProperty("items").EnumerateArray())
            .Select(i => i.GetProperty("entityId").GetString()!)];

    private static bool Op(JsonElement entity, string op) => entity.GetProperty("operations").GetProperty(op).GetBoolean();

    [Fact]
    public async Task Sales_HasNoReadableCost_AndOnlyItsEntities()
    {
        var meta = await Meta(stack.Alice);
        Assert.Equal([Category.EntityId, Customer.EntityId, Product.EntityId, PurchaseOrder.EntityId, PurchaseOrderLine.EntityId,
            StockMovement.EntityId, Supplier.EntityId, Tag.EntityId, Warehouse.EntityId], Entities(meta).Select(e => e.GetProperty("id").GetString()).Order());
        var product = Entity(meta, Product.EntityId);
        var cost = product.GetProperty("members").EnumerateArray().Single(m => m.GetProperty("name").GetString() == "Cost");
        Assert.False(cost.GetProperty("canRead").GetBoolean());
        Assert.DoesNotContain("Cost", product.GetProperty("listView").GetProperty("columns").EnumerateArray().Select(c => c.GetString()));
        Assert.False(Op(product, "delete"));
        Assert.DoesNotContain(Warehouse.EntityId, NavigationIds(meta));
        Assert.DoesNotContain(SensorReading.EntityId, NavigationIds(meta));
    }

    [Fact]
    public async Task Viewer_HasNoWriteOperations_AndNoCost()
    {
        var meta = await Meta(stack.Victor);
        Assert.NotEmpty(Entities(meta));
        foreach (var entity in Entities(meta))
        {
            Assert.False(Op(entity, "write") || Op(entity, "create") || Op(entity, "delete"), entity.GetProperty("id").GetString());
            Assert.All(entity.GetProperty("members").EnumerateArray(), m =>
                Assert.False(m.GetProperty("canWrite").GetBoolean() || m.GetProperty("canCreate").GetBoolean()));
        }
        Assert.DoesNotContain(Entity(meta, Product.EntityId).GetProperty("members").EnumerateArray(), m => m.GetProperty("name").GetString() == "Cost");
        Assert.DoesNotContain(SensorReading.EntityId, Entities(meta).Select(e => e.GetProperty("id").GetString()));
        Assert.DoesNotContain(SensorReading.EntityId, NavigationIds(meta));
    }

    [Fact]
    public async Task TelemetryOperator_HasNoInventoryNavigation()
    {
        var meta = await Meta(stack.Tina);
        var navigation = NavigationIds(meta);
        Assert.Equal([Device.EntityId, SensorReading.EntityId], navigation.Order());
        Assert.DoesNotContain(navigation, id => id.StartsWith("Inventory.", StringComparison.Ordinal));
        Assert.DoesNotContain(Entities(meta), e => e.GetProperty("module").GetString() == "Inventory");
        // Device.WarehouseId points at an entity the role cannot read: no reference target and no lookup path are disclosed.
        var warehouse = Entity(meta, Device.EntityId).GetProperty("members").EnumerateArray().Single(m => m.GetProperty("name").GetString() == "WarehouseId");
        Assert.False(warehouse.TryGetProperty("reference", out _));
        Assert.False(warehouse.TryGetProperty("lookupPath", out _));
    }

    [Fact]
    public async Task ReferenceTargetsAreTrimmed_ForTestRoles()
    {
        var blind = await Meta(stack.Client(DemoTenants.Alice, DemoTenants.TenantA, TestRoles.CategoryBlind));
        Assert.Equal([Product.EntityId], Entities(blind).Select(e => e.GetProperty("id").GetString()));
        var product = Entity(blind, Product.EntityId);
        var category = product.GetProperty("members").EnumerateArray().Single(m => m.GetProperty("name").GetString() == "CategoryId");
        Assert.False(category.TryGetProperty("reference", out _));
        Assert.DoesNotContain("Category.Name", product.GetProperty("listView").GetProperty("columns").EnumerateArray().Select(c => c.GetString()));
    }

    [Fact]
    public async Task UnknownRole_SeesNothing()
    {
        var meta = await Meta(stack.Client(Guid.CreateVersion7(), DemoTenants.TenantA, "Administrators", "admin", "ADMINISTRATOR"));
        Assert.Empty(Entities(meta));
        Assert.Empty(NavigationIds(meta));
        Assert.False(meta.GetProperty("administrative").GetBoolean());
        await (await stack.Client(Guid.CreateVersion7(), DemoTenants.TenantA, "admin").PostJson(Http.QueryUrl(Product.EntityId), "{}"))
            .Problem(HttpStatusCode.Forbidden);
    }
}
