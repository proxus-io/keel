namespace Keel.AspNetCore.Tests;

public sealed class MetaTests(ApiFixture api)
{
    private async Task<(JsonElement Json, string ETag)> Meta(params string[] roles)
    {
        var response = await api.Client(Guid.CreateVersion7(), Guid.CreateVersion7(), roles).GetAsync("/api/meta");
        var json = await response.Json();
        Assert.Contains("no-cache", response.Headers.CacheControl!.ToString());
        return (json, response.Headers.ETag!.Tag);
    }

    private static JsonElement Entity(JsonElement meta, string id) =>
        meta.GetProperty("entities").EnumerateArray().Single(e => e.GetProperty("id").GetString() == id);

    private static List<string> Ids(JsonElement meta) =>
        [.. meta.GetProperty("entities").EnumerateArray().Select(e => e.GetProperty("id").GetString()!)];

    private static JsonElement Member(JsonElement entity, string name) =>
        entity.GetProperty("members").EnumerateArray().Single(m => m.GetProperty("name").GetString() == name);

    private static List<string> Strings(JsonElement e) => [.. e.EnumerateArray().Select(x => x.GetString()!)];

    [Fact]
    public async Task Administrator_SeesWholeModel_WithViewsAndNavigation()
    {
        var (meta, _) = await Meta(SampleRoles.Administrator);
        Assert.True(meta.GetProperty("administrative").GetBoolean());
        Assert.Equal(18, Ids(meta).Count);
        var product = Entity(meta, Product.EntityId);
        Assert.Equal("entity", product.GetProperty("kind").GetString());
        Assert.Equal("Id", product.GetProperty("key").GetString());
        Assert.Equal("Name", product.GetProperty("display").GetString());
        var ops = product.GetProperty("operations");
        Assert.True(ops.GetProperty("read").GetBoolean() && ops.GetProperty("write").GetBoolean() && ops.GetProperty("create").GetBoolean()
                    && ops.GetProperty("delete").GetBoolean() && ops.GetProperty("navigate").GetBoolean());

        var columns = Strings(product.GetProperty("listView").GetProperty("columns"));
        Assert.Equal(["PhotoId", "Name", "Sku", "Price", "Cost", "Stock", "Status", "Category.Name", "OwnerId", "ReleasedOn", "Attributes", "UpdatedAt",
            "SupplierNotes"], columns);
        Assert.True(ops.GetProperty("history").GetBoolean() && ops.GetProperty("export").GetBoolean());
        Assert.True(Member(product, "SupplierNotes").GetProperty("sensitive").GetBoolean());
        Assert.False(Member(product, "Name").TryGetProperty("sensitive", out _));
        var detail = Strings(product.GetProperty("detailView").GetProperty("items"));
        Assert.Equal("Inventory.Product.Name", detail[0]);
        Assert.DoesNotContain("Inventory.Product.Id", detail);

        var category = Member(product, "CategoryId");
        Assert.Equal(Category.EntityId, category.GetProperty("reference").GetString());
        Assert.Equal("Category.Name", category.GetProperty("lookupPath").GetString());
        var status = Member(product, "Status");
        Assert.Equal("enum", status.GetProperty("dataType").GetString());
        Assert.Equal(["Draft", "Active", "Discontinued"], status.GetProperty("enumValues").EnumerateArray().Select(v => v.GetProperty("caption").GetString()));
        var name = Member(product, "Name");
        Assert.True(name.GetProperty("required").GetBoolean());
        Assert.Equal(200, name.GetProperty("maxLength").GetInt32());
        Assert.False(Member(product, "UpdatedAt").GetProperty("canWrite").GetBoolean()); // read-only member

        var reading = Entity(meta, SensorReading.EntityId);
        Assert.Equal("telemetry", reading.GetProperty("kind").GetString());
        Assert.Equal("Timestamp", reading.GetProperty("time").GetString());
        Assert.False(reading.GetProperty("operations").GetProperty("write").GetBoolean());

        var groups = meta.GetProperty("navigation").EnumerateArray().Select(g => g.GetProperty("group").GetString()).ToList();
        Assert.Equal(["Default", "Equipment", "Master data", "Purchasing", "Sales", "Telemetry"], groups);
    }

    [Fact]
    public async Task Sales_IsTrimmed()
    {
        var (meta, _) = await Meta(SampleRoles.Sales);
        Assert.Equal([Category.EntityId, Customer.EntityId, Product.EntityId, PurchaseOrder.EntityId, PurchaseOrderLine.EntityId, StockMovement.EntityId,
            Supplier.EntityId, Tag.EntityId, Warehouse.EntityId], Ids(meta).Order());
        var product = Entity(meta, Product.EntityId);
        var ops = product.GetProperty("operations");
        Assert.True(ops.GetProperty("read").GetBoolean() && ops.GetProperty("create").GetBoolean());
        Assert.True(ops.GetProperty("write").GetBoolean());   // object-level: own products
        Assert.False(ops.GetProperty("delete").GetBoolean());

        // Cost: creatable (no write deny) but never readable ⇒ not filterable/sortable/groupable and not a list column.
        var cost = Member(product, "Cost");
        Assert.False(cost.GetProperty("canRead").GetBoolean());
        Assert.True(cost.GetProperty("canCreate").GetBoolean());
        Assert.False(cost.GetProperty("filterable").GetBoolean() || cost.GetProperty("sortable").GetBoolean() || cost.GetProperty("groupable").GetBoolean());
        Assert.DoesNotContain("Cost", Strings(product.GetProperty("listView").GetProperty("columns")));

        var category = Entity(meta, Category.EntityId).GetProperty("operations");
        Assert.False(category.GetProperty("write").GetBoolean() || category.GetProperty("create").GetBoolean());
    }

    [Fact]
    public async Task SalesRep_ReadsAndWritesProductsAtObjectLevel_AndNeverSeesCost()
    {
        var (meta, _) = await Meta(SampleRoles.SalesRep);
        Assert.Equal([Category.EntityId, Product.EntityId, Tag.EntityId], Ids(meta).Order());
        var product = Entity(meta, Product.EntityId);
        var ops = product.GetProperty("operations");
        Assert.True(ops.GetProperty("read").GetBoolean() && ops.GetProperty("write").GetBoolean() && ops.GetProperty("create").GetBoolean()
                    && ops.GetProperty("navigate").GetBoolean());
        Assert.False(ops.GetProperty("delete").GetBoolean());
        var cost = Member(product, "Cost");
        Assert.False(cost.GetProperty("canRead").GetBoolean() || cost.GetProperty("filterable").GetBoolean());
        Assert.DoesNotContain("Cost", Strings(product.GetProperty("listView").GetProperty("columns")));
        Assert.Equal("Category.Name", Member(product, "CategoryId").GetProperty("lookupPath").GetString());
        var items = meta.GetProperty("navigation").EnumerateArray().SelectMany(g => g.GetProperty("items").EnumerateArray())
            .Select(i => i.GetProperty("entityId").GetString()).ToList();
        Assert.Equal([Category.EntityId, Product.EntityId], items.Order());
        var category = Entity(meta, Category.EntityId).GetProperty("operations");
        Assert.False(category.GetProperty("write").GetBoolean() || category.GetProperty("create").GetBoolean());
    }

    [Fact]
    public async Task Viewer_And_TelemetryOperator_AreTrimmed()
    {
        var (viewer, _) = await Meta(SampleRoles.Viewer);
        Assert.DoesNotContain(SensorReading.EntityId, Ids(viewer));
        Assert.DoesNotContain("Telemetry", viewer.GetProperty("navigation").EnumerateArray()
            .SelectMany(g => g.GetProperty("items").EnumerateArray()).Select(i => i.GetProperty("entityId").GetString()!.Split('.')[1]));
        Assert.False(Entity(viewer, Product.EntityId).GetProperty("operations").GetProperty("write").GetBoolean());

        var (tina, _) = await Meta(SampleRoles.TelemetryOperator);
        Assert.Equal([Device.EntityId, SensorReading.EntityId], Ids(tina).Order());
        // Device.WarehouseId references an entity the role cannot read: no reference target, no lookup path.
        var warehouse = Member(Entity(tina, Device.EntityId), "WarehouseId");
        Assert.False(warehouse.TryGetProperty("reference", out _));
        Assert.Equal("WarehouseId", Strings(Entity(tina, Device.EntityId).GetProperty("listView").GetProperty("columns"))[2]);
    }

    [Fact]
    public async Task ETag_DependsOnRoleSetOnly_And_Supports304()
    {
        var (_, sales1) = await Meta(SampleRoles.Sales);
        var (_, sales2) = await Meta(SampleRoles.Sales, "NotARole");
        var (_, viewer) = await Meta(SampleRoles.Viewer);
        Assert.Equal(sales1, sales2);
        Assert.NotEqual(sales1, viewer);

        var client = api.Client(Guid.CreateVersion7(), Guid.CreateVersion7(), SampleRoles.Sales);
        client.DefaultRequestHeaders.TryAddWithoutValidation("If-None-Match", sales1);
        var response = await client.GetAsync("/api/meta");
        Assert.Equal(HttpStatusCode.NotModified, response.StatusCode);
        Assert.Equal(sales1, response.Headers.ETag!.Tag);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());

        var other = api.Client(Guid.CreateVersion7(), Guid.CreateVersion7(), SampleRoles.Viewer);
        other.DefaultRequestHeaders.TryAddWithoutValidation("If-None-Match", sales1);
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync("/api/meta")).StatusCode);
    }

    private static IEnumerable<JsonElement> Nodes(JsonElement node)
    {
        yield return node;
        if (node.TryGetProperty("children", out var children))
            foreach (var c in children.EnumerateArray())
                foreach (var d in Nodes(c)) yield return d;
    }

    [Fact]
    public async Task Views_LayoutNamedViewsAndAppearance_AreTrimmedPerRole()
    {
        var (admin, _) = await Meta(SampleRoles.Administrator);
        var product = Entity(admin, Product.EntityId);
        var detail = product.GetProperty("detailView");
        Assert.Equal("Inventory.Product.DetailView", detail.GetProperty("id").GetString());
        var layout = detail.GetProperty("layout");
        Assert.Equal("root", layout.GetProperty("type").GetString());
        var ids = Nodes(layout).Select(n => n.GetProperty("id").GetString()).ToList();
        Assert.Equal(["$root", "group:Identity", "Name", "Sku", "CategoryId", "Status", "PhotoId", "tabs:Main", "tab:Pricing", "Price", "Cost", "Margin",
            "tab:Stock", "Stock", "Movements", "tab:Tags", "Tags", "tab:Attachments", "panel:attachments", "tab:Alarms", "panel:alarms", "tab:History", "panel:history", "OwnerId", "ReleasedOn", "Attributes", "UpdatedAt",
            "SupplierNotes"], ids);
        Assert.Equal("history", Nodes(layout).Single(n => n.GetProperty("id").GetString() == "panel:history").GetProperty("panel").GetString());
        var movements = Nodes(layout).Single(n => n.GetProperty("id").GetString() == "Movements");
        Assert.Equal(("Inventory.Product.Movements", "list"), (movements.GetProperty("collection").GetString(), movements.GetProperty("display").GetString()));
        Assert.Equal("Inventory.Product.Price", Nodes(layout).Single(n => n.GetProperty("id").GetString() == "Price").GetProperty("member").GetString());
        // items keep their meaning: member ids in layout order (calculated included)
        Assert.Contains("Inventory.Product.Margin", Strings(detail.GetProperty("items")));

        var list = product.GetProperty("listView");
        Assert.Equal(["UpdatedAt"], Strings(list.GetProperty("hiddenColumns")));
        Assert.Equal(90, list.GetProperty("widths").GetProperty("Stock").GetInt32());
        Assert.Equal("Name", list.GetProperty("sort")[0].GetProperty("field").GetString());
        Assert.Equal(["Name"], Strings(product.GetProperty("lookupView").GetProperty("columns")));
        var quick = product.GetProperty("views").EnumerateArray().Single();
        Assert.Equal(("Inventory.Product.Quick.DetailView", "detail", "Quick", "Quick edit"), (quick.GetProperty("id").GetString(),
            quick.GetProperty("kind").GetString(), quick.GetProperty("name").GetString(), quick.GetProperty("caption").GetString()));
        Assert.Equal(["Inventory.Product.Name", "Inventory.Product.Price", "Inventory.Product.Status"], Strings(quick.GetProperty("items")));

        var appearance = product.GetProperty("appearance").EnumerateArray().ToList();
        Assert.Equal(["Inventory.Product.Appearance.Discontinued", "Inventory.Product.Appearance.DiscontinuedLocked", "Inventory.Product.Appearance.LowStock"],
            appearance.Select(a => a.GetProperty("id").GetString()));
        Assert.Equal("""{"field":"Stock","op":"lt","value":10}""", appearance[2].GetProperty("criteria").GetRawText());
        Assert.Equal(("detail", false), (appearance[1].GetProperty("context").GetString(), appearance[1].GetProperty("enabled").GetBoolean()));
        Assert.True(appearance[0].GetProperty("strike").GetBoolean());

        // Sales: no Cost or Margin anywhere in the layout, no empty group or tab.
        var (sales, _) = await Meta(SampleRoles.Sales);
        var salesLayout = Entity(sales, Product.EntityId).GetProperty("detailView").GetProperty("layout");
        var salesIds = Nodes(salesLayout).Select(n => n.GetProperty("id").GetString()).ToList();
        Assert.DoesNotContain("Margin", salesIds);
        Assert.All(Nodes(salesLayout).Where(n => n.GetProperty("type").GetString() is "group" or "tab" or "tabs"),
            n => Assert.NotEmpty(n.GetProperty("children").EnumerateArray()));
        var (viewer, _) = await Meta(SampleRoles.Viewer);
        var viewerProduct = Entity(viewer, Product.EntityId);
        var viewerIds = Nodes(viewerProduct.GetProperty("detailView").GetProperty("layout")).Select(n => n.GetProperty("id").GetString()).ToList();
        Assert.DoesNotContain("Cost", viewerIds);
        // History for readers (Product), DenyHistory (PurchaseOrder: no operation, no panel, no empty tab), DenyExport (Product).
        Assert.Contains("panel:history", viewerIds);
        Assert.True(viewerProduct.GetProperty("operations").GetProperty("history").GetBoolean());
        Assert.False(viewerProduct.GetProperty("operations").GetProperty("export").GetBoolean());
        var viewerOrder = Entity(viewer, PurchaseOrder.EntityId);
        Assert.False(viewerOrder.GetProperty("operations").GetProperty("history").GetBoolean());
        var orderIds = Nodes(viewerOrder.GetProperty("detailView").GetProperty("layout")).Select(n => n.GetProperty("id").GetString()).ToList();
        Assert.DoesNotContain("panel:history", orderIds);
        Assert.DoesNotContain("tab:History", orderIds);
    }
}
