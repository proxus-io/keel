using static Keel.Integration.Tests.Http;

namespace Keel.Integration.Tests;

/// <summary>(1) Cross-tenant isolation on list/get/lookup/update/delete/group, over the two seeded tenants.</summary>
public sealed class TenantIsolationTests(KeelStack stack)
{
    [Fact]
    public async Task List_ReturnsOnlyOwnTenantRows()
    {
        var a = await stack.Admin.Ids(Product.EntityId);
        var b = await stack.Bob.Ids(Product.EntityId);
        Assert.Equal(40, a.Count);
        Assert.Equal(40, b.Count);
        Assert.Empty(a.Intersect(b));

        // Asking for the other tenant's ids explicitly finds nothing.
        var values = string.Join(",", a.Select(id => $"\"{id}\""));
        Assert.Empty(await stack.Bob.Ids(Product.EntityId, $$$"""{"filter":{"field":"Id","op":"in","values":[{{{values}}}]}}"""));
        Assert.Empty(await stack.Bob.Ids(Product.EntityId, $$$"""{"filter":{"field":"OwnerId","op":"eq","value":"{{{DemoTenants.Alice}}}"}}"""));
    }

    [Fact]
    public async Task Get_OtherTenantObject_Is404()
    {
        foreach (var entity in new[] { Product.EntityId, Category.EntityId, Customer.EntityId, Warehouse.EntityId, StockMovement.EntityId, Device.EntityId })
        {
            var ids = await stack.Admin.Ids(entity);
            Assert.NotEmpty(ids);
            var missing = await (await stack.Bob.GetAsync(DataUrl(entity, Guid.CreateVersion7()))).Problem(HttpStatusCode.NotFound);
            foreach (var id in ids.Take(3))
            {
                // Same answer as for an id that exists nowhere: no cross-tenant existence oracle.
                Assert.Equal(missing, await (await stack.Bob.GetAsync(DataUrl(entity, id))).Problem(HttpStatusCode.NotFound));
                await (await stack.Admin.GetAsync(DataUrl(entity, id))).Json();
            }
        }
    }

    [Fact]
    public async Task Lookup_ReturnsOnlyOwnTenantObjects()
    {
        var aProducts = await stack.Admin.Ids(Product.EntityId);
        var aCategories = await stack.Admin.Ids(Category.EntityId);
        var products = await (await stack.Bob.GetAsync(LookupUrl(Product.EntityId, "item"))).Json();
        var categories = await (await stack.Bob.GetAsync(LookupUrl(Category.EntityId))).Json();
        Assert.Equal(40, products.GetProperty("items").GetArrayLength()); // every seeded product of B matches "item"
        Assert.DoesNotContain(products.GetProperty("items").EnumerateArray(), i => aProducts.Contains(i.GetProperty("Id").GetGuid()));
        Assert.Equal(5, categories.GetProperty("items").GetArrayLength());
        Assert.DoesNotContain(categories.GetProperty("items").EnumerateArray(), i => aCategories.Contains(i.GetProperty("Id").GetGuid()));
    }

    [Fact]
    public async Task UpdateAndDelete_OtherTenantObject_Is404_AndChangesNothing()
    {
        var id = (await stack.Admin.Ids(Product.EntityId)).First();
        var before = await (await stack.Admin.GetAsync(DataUrl(Product.EntityId, id))).Json();

        await (await stack.Bob.PatchJson(DataUrl(Product.EntityId, id), """{"stock":999999,"name":"pwned"}""")).Problem(HttpStatusCode.NotFound);
        await (await stack.Bob.DeleteAsync(DataUrl(Product.EntityId, id))).Problem(HttpStatusCode.NotFound);
        var category = (await stack.Admin.Ids(Category.EntityId)).First();
        await (await stack.Bob.DeleteAsync(DataUrl(Category.EntityId, category))).Problem(HttpStatusCode.NotFound);

        var after = await (await stack.Admin.GetAsync(DataUrl(Product.EntityId, id))).Json();
        Assert.Equal(before.GetRawText(), after.GetRawText());
        await (await stack.Admin.GetAsync(DataUrl(Category.EntityId, category))).Json();
    }

    [Fact]
    public async Task GroupsAndCounts_IncludeOnlyOwnTenantRows()
    {
        var bRows = await stack.Bob.AllRows(Product.EntityId);
        var totals = await (await stack.Bob.PostJson(QueryUrl(Product.EntityId), """{"aggregates":[{"field":"Price","fn":"sum"}]}""")).Json();
        var total = Assert.Single(totals.Groups());
        Assert.Equal(40, total.GetProperty("count").GetInt64());
        Assert.Equal(bRows.Sum(r => r.GetProperty("Price").GetDecimal()), total.GetProperty("aggregates").GetProperty("Sum(Price)").GetDecimal());

        var byOwner = await (await stack.Bob.PostJson(QueryUrl(Product.EntityId), """{"groupBy":"OwnerId"}""")).Json();
        var group = Assert.Single(byOwner.Groups());
        Assert.Equal(DemoTenants.Bob, group.GetProperty("key").GetGuid());
        Assert.Equal(40, group.GetProperty("count").GetInt64());

        var byCategory = await (await stack.Bob.PostJson(QueryUrl(Product.EntityId), """{"groupBy":"Category.Name"}""")).Json();
        Assert.Equal(40, byCategory.Groups().Sum(g => g.GetProperty("count").GetInt64()));
    }
}
