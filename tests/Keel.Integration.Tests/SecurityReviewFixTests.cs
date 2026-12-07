using static Keel.Integration.Tests.Http;

namespace Keel.Integration.Tests;

/// <summary>
/// Regression tests for the 2026-12 security review (core and HTTP findings) through the HTTP API. Reference-path permission
/// predicates (core-1) are covered by <see cref="ReferencePermissionTests"/>.
/// </summary>
public sealed class SecurityReviewFixTests(KeelStack stack)
{
    private static string CollectionUrl(string entity, Guid id, string name, string verb = "query") =>
        $"/api/data/{entity}/{id}/collections/{name}/{verb}";

    private static async Task<Guid> Create(HttpClient client, string entity, string body) =>
        (await (await client.PostJson(DataUrl(entity), body)).Json(HttpStatusCode.Created)).GetProperty("Id").GetGuid();

    /// <summary>core-2: a one-to-many collection reveals its inverse reference, so it needs that member readable.</summary>
    [Fact]
    public async Task Collection_with_an_unreadable_inverse_reference_is_hidden_everywhere()
    {
        var t = new Tenant(stack);
        var product = await t.ProductAsync("p", t.ManagerId);
        var warehouse = await Create(t.Manager, Warehouse.EntityId, """{"name":"Main","code":"MAIN"}""");
        var movement = await Create(t.Manager, StockMovement.EntityId, $$"""{"productId":"{{product}}","warehouseId":"{{warehouse}}","quantity":3}""");
        var client = t.As(Guid.CreateVersion7(), TestRoles.MovementOwnerBlind);

        // Movements themselves stay readable (without ProductId)...
        var row = Assert.Single(await client.AllRows(StockMovement.EntityId));
        Assert.False(row.TryGetProperty("ProductId", out _));
        // ...but nothing maps them to their product.
        var missing = await (await client.PostJson(CollectionUrl(Product.EntityId, product, "Nope"), "{}")).Problem(HttpStatusCode.NotFound);
        Assert.Equal(missing, await (await client.PostJson(CollectionUrl(Product.EntityId, product, "Movements"), "{}")).Problem(HttpStatusCode.NotFound));
        var any = "{\"filter\":{\"collection\":\"Movements\",\"op\":\"any\",\"where\":{\"field\":\"Id\",\"op\":\"eq\",\"value\":\"" + movement + "\"}}}";
        var unknown = """{"filter":{"collection":"Nope","op":"any"}}""";
        Assert.Equal(
            (await (await client.PostJson(QueryUrl(Product.EntityId), unknown)).Problem(HttpStatusCode.BadRequest)).Replace("Nope", "Movements"),
            await (await client.PostJson(QueryUrl(Product.EntityId), any)).Problem(HttpStatusCode.BadRequest));
        var detail = await (await client.GetAsync(DataUrl(Product.EntityId, product))).Json();
        Assert.False(detail.TryGetProperty("$counts", out var counts) && counts.TryGetProperty("Movements", out _));

        var meta = await (await client.GetAsync("/api/meta")).Json();
        var entity = meta.GetProperty("entities").EnumerateArray().Single(e => e.GetProperty("id").GetString() == Product.EntityId);
        if (entity.TryGetProperty("collections", out var collections))
            Assert.DoesNotContain("Movements", collections.EnumerateArray().Select(c => c.GetProperty("name").GetString()));
        Assert.DoesNotContain("\"Movements\"", entity.GetRawText(), StringComparison.Ordinal); // no view node either

        // A manager still sees the collection.
        Assert.Equal(1, (await t.GetAsync(Product.EntityId, product)).GetProperty("$counts").GetProperty("Movements").GetInt32());
    }

    private static async Task<List<(string Entity, Guid Id, string Op)>> History(HttpClient client, string entity, Guid id) =>
        [.. (await (await client.GetAsync(AuditLeakTests.HistoryUrl(entity, id))).Json()).GetProperty("entries").EnumerateArray()
            .Select(e => (e.GetProperty("entityId").GetString()!, e.GetProperty("objectId").GetGuid(), e.GetProperty("op").GetString()!))];

    /// <summary>core-3 / http-1: the history of an owner includes its aggregated parts' entries only where the caller may read the part.</summary>
    [Fact]
    public async Task Owner_history_shows_only_part_entries_the_caller_may_read()
    {
        var t = new Tenant(stack);
        var supplier = await Create(t.Manager, Supplier.EntityId, """{"name":"S"}""");
        var p1 = await t.ProductAsync("h1", t.ManagerId);
        var p2 = await t.ProductAsync("h2", t.ManagerId);
        var order = await Create(t.Manager, PurchaseOrder.EntityId, $$"""{"SupplierId":"{{supplier}}","Lines":[{"ProductId":"{{p1}}","Quantity":2,"UnitPrice":1},{"ProductId":"{{p2}}","Quantity":500,"UnitPrice":1}]}""");
        var lines = (await (await t.Manager.PostJson(CollectionUrl(PurchaseOrder.EntityId, order, "Lines"), "{}")).Json()).GetProperty("rows").EnumerateArray()
            .ToDictionary(r => r.GetProperty("Quantity").GetInt32(), r => r.GetProperty("Id").GetGuid());
        var (small, big) = (lines[2], lines[500]);
        var lineId = PurchaseOrderLine.EntityId;

        var all = await History(t.Manager, PurchaseOrder.EntityId, order);
        Assert.Contains(all, e => e.Entity == lineId && e.Id == big);
        var smallOnly = t.As(Guid.CreateVersion7(), TestRoles.SmallLines);
        var visible = await History(smallOnly, PurchaseOrder.EntityId, order);
        Assert.Contains(visible, e => e.Entity == PurchaseOrder.EntityId);
        Assert.Equal([small], visible.Where(e => e.Entity == lineId).Select(e => e.Id).Distinct()); // before the fix: big too
        var denied = await History(t.As(Guid.CreateVersion7(), TestRoles.LineHistoryDenied), PurchaseOrder.EntityId, order);
        Assert.Contains(denied, e => e.Entity == PurchaseOrder.EntityId);
        Assert.DoesNotContain(denied, e => e.Entity == lineId);

        // A deleted part can no longer be checked against an object-restricted read predicate: its entries are dropped.
        await (await t.Manager.PatchJson(DataUrl(PurchaseOrder.EntityId, order), $$"""{"Lines":[{"Id":"{{small}}","$delete":true}]}""")).Json();
        Assert.DoesNotContain(await History(smallOnly, PurchaseOrder.EntityId, order), e => e.Entity == lineId);
        Assert.Contains(await History(t.Manager, PurchaseOrder.EntityId, order), e => e.Entity == lineId && e.Id == small && e.Op == "delete");
    }

    /// <summary>core-4: an update re-checks the READ predicate on the new row too (as insert does), not only the write predicate.</summary>
    [Fact]
    public async Task Update_cannot_move_an_object_out_of_the_callers_read_scope()
    {
        var t = new Tenant(stack);
        var me = Guid.CreateVersion7();
        var victim = Guid.CreateVersion7();
        var mine = await t.ProductAsync("mine", me);
        var client = t.As(me, TestRoles.ReadOwnWriteAll);

        var create = await (await client.PostJson(DataUrl(Product.EntityId),
            $$"""{"name":"c","sku":"c-sku","price":1,"cost":1,"ownerId":"{{victim}}"}""")).Problem(HttpStatusCode.Forbidden);
        var update = await (await client.PatchJson(DataUrl(Product.EntityId, mine), $$"""{"ownerId":"{{victim}}"}""")).Problem(HttpStatusCode.Forbidden);
        Assert.NotEmpty(create);
        Assert.NotEmpty(update);
        Assert.Equal(me, (await t.GetAsync(Product.EntityId, mine)).GetProperty("OwnerId").GetGuid()); // rolled back
        await (await client.PatchJson(DataUrl(Product.EntityId, mine), """{"name":"still mine"}""")).Json();
    }

    /// <summary>http-2: view-as never reads more than the administrator may — the administrator's own DenyHistory still applies.</summary>
    [Fact]
    public async Task ViewAs_does_not_bypass_the_administrators_history_deny()
    {
        var t = new Tenant(stack);
        var product = await t.ProductAsync("vh", t.ManagerId);
        var admin = t.As(Guid.CreateVersion7(), TestRoles.AdminNoProductHistory);
        var detail = await (await admin.GetAsync(AuditLeakTests.HistoryUrl(Product.EntityId, product))).Problem(HttpStatusCode.Forbidden);
        var token = (await (await admin.PostJson("/api/security/view-as", """{"roles":["Manager"],"reason":"ticket"}""")).Json())
            .GetProperty("token").GetString()!;
        var view = stack.Factory.CreateClient();
        view.DefaultRequestHeaders.Authorization = admin.DefaultRequestHeaders.Authorization;
        view.DefaultRequestHeaders.Add("X-Keel-View-As", token);

        await (await view.GetAsync(DataUrl(Product.EntityId, product))).Json(); // reads as Manager still work
        Assert.Equal(detail, await (await view.GetAsync(AuditLeakTests.HistoryUrl(Product.EntityId, product))).Problem(HttpStatusCode.Forbidden));
        await (await t.Manager.GetAsync(AuditLeakTests.HistoryUrl(Product.EntityId, product))).Json(); // a real Manager may
    }
}
