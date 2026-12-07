using static Keel.Integration.Tests.Http;

namespace Keel.Integration.Tests;

/// <summary>(7) IDOR: object ids of another tenant — in the URL or inside a body — behave exactly like ids that do not exist.</summary>
public sealed class IdorTests(KeelStack stack)
{
    public static TheoryData<string, string> Entities => new()
    {
        { Product.EntityId, """{"stock":1}""" },
        { Category.EntityId, """{"name":"x"}""" },
        { Customer.EntityId, """{"name":"x"}""" },
        { Warehouse.EntityId, """{"name":"x"}""" },
        { StockMovement.EntityId, """{"quantity":1}""" },
        { Device.EntityId, """{"name":"x"}""" },
    };

    [Theory]
    [MemberData(nameof(Entities))]
    public async Task UrlIdsOfAnotherTenant_Are404_OnGetPatchDelete(string entity, string patch)
    {
        var victim = (await stack.Admin.Ids(entity)).First();
        var before = (await (await stack.Admin.GetAsync(DataUrl(entity, victim))).Json()).GetRawText();
        var missing = Guid.CreateVersion7();
        foreach (var attacker in new[] { stack.Bob, stack.AdminB })
        {
            Assert.Equal(await (await attacker.GetAsync(DataUrl(entity, missing))).Problem(HttpStatusCode.NotFound),
                await (await attacker.GetAsync(DataUrl(entity, victim))).Problem(HttpStatusCode.NotFound));
            Assert.Equal(await (await attacker.PatchJson(DataUrl(entity, missing), patch)).Problem(HttpStatusCode.NotFound),
                await (await attacker.PatchJson(DataUrl(entity, victim), patch)).Problem(HttpStatusCode.NotFound));
            Assert.Equal(await (await attacker.DeleteAsync(DataUrl(entity, missing))).Problem(HttpStatusCode.NotFound),
                await (await attacker.DeleteAsync(DataUrl(entity, victim))).Problem(HttpStatusCode.NotFound));
            var filter = $$$"""{"filter":{"field":"Id","op":"eq","value":"{{{victim}}}"}}""";
            Assert.Empty(await attacker.Ids(entity, filter));
        }
        Assert.Equal(before, (await (await stack.Admin.GetAsync(DataUrl(entity, victim))).Json()).GetRawText());
    }

    [Fact]
    public async Task ReferencesToAnotherTenantsObjects_AreRejected_LikeMissingOnes()
    {
        var t = new Tenant(stack);
        var foreignCategory = (await stack.Admin.Ids(Category.EntityId)).First();
        var foreignProduct = (await stack.Admin.Ids(Product.EntityId)).First();
        var foreignWarehouse = (await stack.Admin.Ids(Warehouse.EntityId)).First();

        async Task<string> Create(string entity, string body) =>
            await (await t.Manager.PostJson(DataUrl(entity), body)).Problem(HttpStatusCode.BadRequest);

        string ProductWith(Guid category) => $$"""{"name":"P","sku":"S","ownerId":"{{t.ManagerId}}","categoryId":"{{category}}"}""";
        Assert.Equal(await Create(Product.EntityId, ProductWith(Guid.CreateVersion7())), await Create(Product.EntityId, ProductWith(foreignCategory)));

        var ownWarehouse = (await (await t.Manager.PostJson(DataUrl(Warehouse.EntityId), """{"name":"W","code":"W1"}""")).Json(HttpStatusCode.Created))
            .GetProperty("Id").GetGuid();
        string Movement(Guid product, Guid warehouse) =>
            $$"""{"productId":"{{product}}","warehouseId":"{{warehouse}}","quantity":1,"movedAt":"2026-12-01T00:00:00Z"}""";
        Assert.Equal(await Create(StockMovement.EntityId, Movement(Guid.CreateVersion7(), ownWarehouse)),
            await Create(StockMovement.EntityId, Movement(foreignProduct, ownWarehouse)));
        string DeviceWith(Guid warehouse) => $$"""{"name":"D","serialNumber":"SN","warehouseId":"{{warehouse}}"}""";
        Assert.Equal(await Create(Device.EntityId, DeviceWith(Guid.CreateVersion7())), await Create(Device.EntityId, DeviceWith(foreignWarehouse)));

        // Re-pointing an own object at a foreign one fails the same way and leaves it unchanged.
        var own = await t.ProductAsync("Own", t.ManagerId);
        var before = (await t.GetAsync(Product.EntityId, own)).GetRawText();
        var missing = await (await t.Manager.PatchJson(DataUrl(Product.EntityId, own), $$"""{"categoryId":"{{Guid.CreateVersion7()}}"}""")).Problem(HttpStatusCode.BadRequest);
        Assert.Equal(missing, await (await t.Manager.PatchJson(DataUrl(Product.EntityId, own), $$"""{"categoryId":"{{foreignCategory}}"}""")).Problem(HttpStatusCode.BadRequest));
        Assert.Equal(before, (await t.GetAsync(Product.EntityId, own)).GetRawText());

        Assert.Empty(await t.Manager.Ids(StockMovement.EntityId));
        Assert.Empty(await t.Manager.Ids(Device.EntityId));
        Assert.Single(await t.Manager.Ids(Product.EntityId));
    }

    [Fact]
    public async Task ReferenceDisplay_NeverJoinsAcrossTenants()
    {
        // Every product of B shows only B category names (the join carries the tenant), and no B row points at an A category.
        var aCategories = await stack.Admin.Ids(Category.EntityId);
        var bCategoryNames = (await stack.Bob.AllRows(Category.EntityId)).Select(c => c.GetProperty("Name").GetString()).ToHashSet();
        foreach (var row in await stack.Bob.AllRows(Product.EntityId))
        {
            if (row.GetProperty("CategoryId").ValueKind == JsonValueKind.Null) continue;
            Assert.DoesNotContain(row.GetProperty("CategoryId").GetGuid(), aCategories);
            Assert.Contains(row.GetProperty("Category.Name").GetString(), bCategoryNames);
        }
    }
}
