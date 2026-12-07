using static Keel.Integration.Tests.Http;

namespace Keel.Integration.Tests;

/// <summary>
/// Collections end to end (real host, PostgreSQL with RLS): collection queries and counts under parent and child permissions,
/// many-to-many links with missing / foreign / unreadable targets, aggregated writes (paths, member permissions, atomic rollback)
/// and delete behaviors (cascade / set null blocked by child permissions, restrict messages that leak nothing).
/// </summary>
public sealed class CollectionSecurityTests(KeelStack stack)
{
    private static string CollectionUrl(string entity, Guid id, string name, string verb = "query") =>
        $"/api/data/{entity}/{id}/collections/{name}/{verb}";

    private static async Task<Guid> Create(HttpClient client, string entity, string body) =>
        (await (await client.PostJson(DataUrl(entity), body)).Json(HttpStatusCode.Created)).GetProperty("Id").GetGuid();

    private static async Task<List<JsonElement>> Elements(HttpClient client, string entity, Guid id, string name, string body = """{"take":1000}""") =>
        [.. (await (await client.PostJson(CollectionUrl(entity, id, name), body)).Json()).GetProperty("rows").EnumerateArray()];

    [Fact]
    public async Task CollectionQuery_UnreadableParent_IsIndistinguishableFromMissing()
    {
        var t = new Tenant(stack);
        var other = await t.ProductAsync("theirs", Guid.CreateVersion7());
        var own = t.As(Guid.CreateVersion7(), TestRoles.OwnProducts);
        var hidden = await own.PostJson(CollectionUrl(Product.EntityId, other, "Movements"), "{}");
        var missing = await own.PostJson(CollectionUrl(Product.EntityId, Guid.CreateVersion7(), "Movements"), "{}");
        var unknown = await t.Manager.PostJson(CollectionUrl(Product.EntityId, other, "Nope"), "{}");
        Assert.Equal(await missing.Problem(HttpStatusCode.NotFound), await hidden.Problem(HttpStatusCode.NotFound));
        await unknown.Problem(HttpStatusCode.NotFound);
        // OwnProducts cannot read movements at all: the collection does not exist for it (404), and its meta does not list it.
        var mine = await t.ProductAsync("mine", Guid.CreateVersion7());
        await (await own.PostJson(CollectionUrl(Product.EntityId, mine, "Movements"), "{}")).Problem(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task CollectionQuery_AndCounts_ApplyTheChildReadPredicateAndTenant()
    {
        var t = new Tenant(stack);
        var product = await t.ProductAsync("p", t.ManagerId);
        var warehouse = await Create(t.Manager, Warehouse.EntityId, """{"name":"W","code":"W1","city":"Izmir"}""");
        foreach (var q in new[] { 5, -3, 7, -1 })
            await Create(t.Manager, StockMovement.EntityId, $$"""{"productId":"{{product}}","warehouseId":"{{warehouse}}","quantity":{{q}}}""");

        var all = await Elements(t.Manager, Product.EntityId, product, "Movements");
        Assert.Equal(4, all.Count);
        var inbound = t.As(Guid.CreateVersion7(), TestRoles.InboundOnly);
        var rows = await Elements(inbound, Product.EntityId, product, "Movements");
        Assert.Equal([5, 7], rows.Select(r => r.GetProperty("Quantity").GetInt32()).Order());
        var detail = await (await inbound.GetAsync(DataUrl(Product.EntityId, product))).Json();
        Assert.Equal(2, detail.GetProperty("$counts").GetProperty("Movements").GetInt32());
        Assert.Equal(4, (await t.GetAsync(Product.EntityId, product)).GetProperty("$counts").GetProperty("Movements").GetInt32());

        // Grouped / count queries over the collection see the same rows.
        var groups = await (await inbound.PostJson(CollectionUrl(Product.EntityId, product, "Movements"), """{"aggregates":[{"field":"Quantity","fn":"sum"}]}""")).Json();
        Assert.Equal(12m, groups.Groups()[0].GetProperty("aggregates").GetProperty("Sum(Quantity)").GetDecimal());
        // Collection criteria in a normal query: same child predicate inside EXISTS (no movement < 0 is visible to InboundOnly).
        var negative = """{"filter":{"collection":"Movements","op":"any","where":{"field":"Quantity","op":"lt","value":0}}}""";
        Assert.DoesNotContain(product, await inbound.Ids(Product.EntityId, negative));
        Assert.Contains(product, await t.Manager.Ids(Product.EntityId, negative));
        // Another tenant cannot reach the object through the collection endpoint.
        await (await stack.AdminB.PostJson(CollectionUrl(Product.EntityId, product, "Movements"), "{}")).Problem(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Links_MissingForeignAndUnreadableTargets_FailAlike_AndNeedWriteOnTheOwner()
    {
        var t = new Tenant(stack);
        var product = await t.ProductAsync("p", t.ManagerId);
        var green = await Create(t.Manager, Tag.EntityId, """{"name":"Eco","color":"green"}""");
        var red = await Create(t.Manager, Tag.EntityId, """{"name":"Hot","color":"red"}""");
        var b = new Tenant(stack);
        var foreign = await Create(b.Manager, Tag.EntityId, """{"name":"Eco","color":"green"}""");
        var user = t.As(Guid.CreateVersion7(), TestRoles.GreenTags);
        string Ids(params Guid[] ids) => $$"""{"ids":[{{string.Join(",", ids.Select(i => $"\"{i}\""))}}]}""";

        var messages = new List<string>();
        foreach (var target in new[] { red, foreign, Guid.CreateVersion7() })
            foreach (var verb in new[] { "link", "unlink" })
                messages.Add(await (await user.PostJson(CollectionUrl(Product.EntityId, product, "Tags", verb), Ids(green, target))).Problem(HttpStatusCode.BadRequest));
        Assert.Single(messages.Distinct());
        Assert.Equal("A referenced object does not exist or is still referenced.", messages[0]);
        Assert.Empty(await Elements(t.Manager, Product.EntityId, product, "Tags")); // nothing was linked by the failed requests

        Assert.Equal(1, (await (await user.PostJson(CollectionUrl(Product.EntityId, product, "Tags", "link"), Ids(green))).Json()).GetProperty("affected").GetInt32());
        Assert.Equal(0, (await (await user.PostJson(CollectionUrl(Product.EntityId, product, "Tags", "link"), Ids(green))).Json()).GetProperty("affected").GetInt32());
        await (await t.Manager.PostJson(CollectionUrl(Product.EntityId, product, "Tags", "link"), Ids(red))).Json();
        // The user sees only the readable linked tag (and counts it so).
        Assert.Equal([green], (await Elements(user, Product.EntityId, product, "Tags")).Select(r => r.GetProperty("Id").GetGuid()));
        Assert.Equal(1, (await (await user.GetAsync(DataUrl(Product.EntityId, product))).Json()).GetProperty("$counts").GetProperty("Tags").GetInt32());
        Assert.Equal(2, (await t.GetAsync(Product.EntityId, product)).GetProperty("$counts").GetProperty("Tags").GetInt32());

        // Write on the owner is required: a reader gets 404 like for a missing owner.
        var viewer = t.As(Guid.CreateVersion7(), SampleRoles.Viewer);
        Assert.Equal(await (await viewer.PostJson(CollectionUrl(Product.EntityId, Guid.CreateVersion7(), "Tags", "link"), Ids(green))).Problem(HttpStatusCode.NotFound),
            await (await viewer.PostJson(CollectionUrl(Product.EntityId, product, "Tags", "link"), Ids(green))).Problem(HttpStatusCode.NotFound));
        // Links are many-to-many only.
        await (await t.Manager.PostJson(CollectionUrl(Product.EntityId, product, "Movements", "link"), Ids(green))).Problem(HttpStatusCode.BadRequest);
        Assert.Equal(1, (await (await user.PostJson(CollectionUrl(Product.EntityId, product, "Tags", "unlink"), Ids(green))).Json()).GetProperty("affected").GetInt32());
        // Deleting a tag removes its links (FK cascade) without touching the product.
        await (await t.Manager.DeleteAsync(DataUrl(Tag.EntityId, red))).Json(HttpStatusCode.NoContent);
        Assert.Empty(await Elements(t.Manager, Product.EntityId, product, "Tags"));
    }

    private static async Task<(Guid Order, Guid P1, Guid P2)> OrderAsync(Tenant t, string n = "1")
    {
        var supplier = await Create(t.Manager, Supplier.EntityId, $$"""{"name":"S{{n}}"}""");
        var p1 = await t.ProductAsync("a" + n, t.ManagerId);
        var p2 = await t.ProductAsync("b" + n, t.ManagerId);
        var json = await (await t.Manager.PostJson(DataUrl(PurchaseOrder.EntityId),
            $$"""{"SupplierId":"{{supplier}}","Lines":[{"ProductId":"{{p1}}","Quantity":2,"UnitPrice":3.5},{"ProductId":"{{p2}}","Quantity":1,"UnitPrice":10}]}""")).Json(HttpStatusCode.Created);
        Assert.Equal(17m, json.GetProperty("OrderTotal").GetDecimal()); // maintained by PurchaseOrderLineLogic in the same transaction
        return (json.GetProperty("Id").GetGuid(), p1, p2);
    }

    [Fact]
    public async Task AggregatedLines_SavedWithTheOrder_ErrorsByPath_AndAtomicRollback()
    {
        var t = new Tenant(stack);
        var (order, p1, p2) = await OrderAsync(t);
        var lines = await Elements(t.Manager, PurchaseOrder.EntityId, order, "Lines");
        Assert.Equal(2, lines.Count);
        Assert.Contains(lines, l => l.GetProperty("LineTotal").GetDecimal() == 7m); // calculated members in aggregated rows
        var first = lines.Single(l => l.GetProperty("ProductId").GetGuid() == p1).GetProperty("Id").GetGuid();
        var second = lines.Single(l => l.GetProperty("ProductId").GetGuid() == p2).GetProperty("Id").GetGuid();

        // An out-of-range value (rejected while reading the body) and a duplicate product (unique key at commit): each error is keyed by
        // its submitted position; nothing is stored.
        var range = await t.Manager.PatchJson(DataUrl(PurchaseOrder.EntityId, order),
            $$"""{"Note":"changed","Lines":[{"Id":"{{first}}","Quantity":0}]}""");
        Assert.True((await range.Json(HttpStatusCode.BadRequest)).GetProperty("errors").TryGetProperty("Lines[0].Quantity", out _));
        var bad = await t.Manager.PatchJson(DataUrl(PurchaseOrder.EntityId, order),
            $$"""{"Note":"changed","Lines":[{"Id":"{{first}}","Quantity":2},{"ProductId":"{{p2}}","Quantity":1,"UnitPrice":1}]}""");
        var errors = (await bad.Json(HttpStatusCode.BadRequest)).GetProperty("errors");
        Assert.True(errors.TryGetProperty("Lines[1].ProductId", out var duplicate), errors.ToString());
        Assert.Equal("This product is already on the order.", duplicate[0].GetString());
        var unchanged = await t.GetAsync(PurchaseOrder.EntityId, order);
        Assert.False(unchanged.TryGetProperty("Note", out var note) && note.ValueKind == JsonValueKind.String);
        Assert.Equal(2, (await Elements(t.Manager, PurchaseOrder.EntityId, order, "Lines")).Count);

        // A valid PATCH with only lines: change, add, delete in one transaction; the total follows.
        var p3 = await t.ProductAsync("c", t.ManagerId);
        var ok = await (await t.Manager.PatchJson(DataUrl(PurchaseOrder.EntityId, order),
            $$"""{"Lines":[{"Id":"{{first}}","Quantity":4},{"Id":"{{second}}","$delete":true},{"ProductId":"{{p3}}","Quantity":1,"UnitPrice":2}]}""")).Json();
        Assert.Equal(16m, ok.GetProperty("OrderTotal").GetDecimal());
        Assert.Equal(2, (await Elements(t.Manager, PurchaseOrder.EntityId, order, "Lines")).Count);

        // Line ids of another order / tenant, or unknown ids, are 404 and roll everything back.
        var (other, _, _) = await OrderAsync(t, "2");
        var foreignLine = (await Elements(t.Manager, PurchaseOrder.EntityId, other, "Lines"))[0].GetProperty("Id").GetGuid();
        await (await t.Manager.PatchJson(DataUrl(PurchaseOrder.EntityId, order),
            $$"""{"Note":"x","Lines":[{"Id":"{{foreignLine}}","$delete":true}]}""")).Problem(HttpStatusCode.NotFound);
        Assert.Equal(2, (await Elements(t.Manager, PurchaseOrder.EntityId, other, "Lines")).Count);
        // The inverse reference is set by the server.
        var inverse = await t.Manager.PatchJson(DataUrl(PurchaseOrder.EntityId, order), $$"""{"Lines":[{"OrderId":"{{other}}","ProductId":"{{p2}}"}]}""");
        Assert.True((await inverse.Json(HttpStatusCode.BadRequest)).GetProperty("errors").TryGetProperty("Lines[0].OrderId", out _));
    }

    [Fact]
    public async Task AggregatedLines_RespectChildMemberPermissions_NoImplicitInheritance()
    {
        var t = new Tenant(stack);
        var (order, p1, _) = await OrderAsync(t);
        var line = (await Elements(t.Manager, PurchaseOrder.EntityId, order, "Lines"))[0].GetProperty("Id").GetGuid();
        var clerk = t.As(Guid.CreateVersion7(), TestRoles.LineClerk);
        await (await clerk.PatchJson(DataUrl(PurchaseOrder.EntityId, order),
            $$"""{"Note":"n","Lines":[{"Id":"{{line}}","UnitPrice":0}]}""")).Problem(HttpStatusCode.Forbidden);
        Assert.Equal(17m, (await t.GetAsync(PurchaseOrder.EntityId, order)).GetProperty("OrderTotal").GetDecimal());
        await (await clerk.PatchJson(DataUrl(PurchaseOrder.EntityId, order), $$"""{"Lines":[{"Id":"{{line}}","Quantity":3}]}""")).Json();

        // Parent permissions do not reach the lines: a role with PurchaseOrder CRUD only cannot touch them.
        var ordersOnly = t.As(Guid.CreateVersion7(), SampleRoles.Viewer);
        await (await ordersOnly.PatchJson(DataUrl(PurchaseOrder.EntityId, order), $$"""{"Lines":[{"Id":"{{line}}","Quantity":1}]}""")).Problem(HttpStatusCode.Forbidden);
        _ = p1;
    }

    [Fact]
    public async Task Cascade_BlockedByChildDeletePermission_RollsBack_ElseDeletesLines()
    {
        var t = new Tenant(stack);
        var (order, _, _) = await OrderAsync(t);
        var noDelete = t.As(Guid.CreateVersion7(), TestRoles.NoLineDelete);
        var detail = await (await noDelete.DeleteAsync(DataUrl(PurchaseOrder.EntityId, order))).Problem(HttpStatusCode.Forbidden);
        Assert.Contains("'Purchase Order Line' objects cannot be deleted", detail);
        Assert.Equal(2, (await Elements(t.Manager, PurchaseOrder.EntityId, order, "Lines")).Count);
        await (await t.Manager.DeleteAsync(DataUrl(PurchaseOrder.EntityId, order))).Json(HttpStatusCode.NoContent);
        Assert.Empty(await t.Manager.Ids(PurchaseOrderLine.EntityId));
    }

    [Fact]
    public async Task SetNull_BlockedByChildWritePermission_ElseClearsTheReference()
    {
        var t = new Tenant(stack);
        var category = await t.CategoryAsync("C");
        var product = await t.ProductAsync("p", t.ManagerId, category: category);
        var categoryOnly = t.As(Guid.CreateVersion7(), TestRoles.CategoryOnly);
        await (await categoryOnly.DeleteAsync(DataUrl(Category.EntityId, category))).Problem(HttpStatusCode.Forbidden);
        Assert.Equal(category, (await t.GetAsync(Product.EntityId, product)).GetProperty("CategoryId").GetGuid());
        await (await t.Manager.DeleteAsync(DataUrl(Category.EntityId, category))).Json(HttpStatusCode.NoContent);
        Assert.Equal(JsonValueKind.Null, (await t.GetAsync(Product.EntityId, product)).GetProperty("CategoryId").ValueKind);
    }

    [Fact]
    public async Task Restrict_FailsWith400_NamingOnlyReadableTypes()
    {
        var t = new Tenant(stack);
        var product = await t.ProductAsync("p", t.ManagerId);
        var warehouse = await Create(t.Manager, Warehouse.EntityId, """{"name":"W","code":"W1","city":"Izmir"}""");
        await Create(t.Manager, StockMovement.EntityId, $$"""{"productId":"{{product}}","warehouseId":"{{warehouse}}","quantity":3,"note":"secret"}""");
        var manager = await (await t.Manager.DeleteAsync(DataUrl(Product.EntityId, product))).Problem(HttpStatusCode.BadRequest);
        Assert.Equal("This 'Product' object cannot be deleted: it is still referenced by 'Stock Movement' objects.", manager);
        var blind = await (await t.As(Guid.CreateVersion7(), TestRoles.ProductsOnly).DeleteAsync(DataUrl(Product.EntityId, product))).Problem(HttpStatusCode.BadRequest);
        Assert.Equal("This 'Product' object cannot be deleted: it is still referenced by other objects.", blind);
        Assert.DoesNotContain("secret", blind + manager);
        await t.GetAsync(Product.EntityId, product);
    }
}
