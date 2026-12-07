using static Keel.Integration.Tests.Http;

namespace Keel.Integration.Tests;

/// <summary>(3) Object criteria: Sales reads every product (type-level Read) but may only write its own
/// (<c>OwnerId = currentUserId</c>); an object-only role sees only its own rows.</summary>
public sealed class ObjectSecurityTests(KeelStack stack)
{
    private static string OwnedBy(Guid owner) => $$$"""{"filter":{"field":"OwnerId","op":"eq","value":"{{{owner}}}"}}""";

    [Fact]
    public async Task Sales_ReadsAllProducts_IncludingForeignOnes()
    {
        var all = await stack.Alice.Ids(Product.EntityId);
        Assert.Equal(await stack.Admin.Ids(Product.EntityId), all);
        var foreign = (await stack.Admin.Ids(Product.EntityId, OwnedBy(DemoTenants.Admin))).First();
        await (await stack.Alice.GetAsync(DataUrl(Product.EntityId, foreign))).Json();
    }

    [Fact]
    public async Task Sales_PatchForeignProduct_Is404_AndNothingChanges()
    {
        var foreign = (await stack.Admin.Ids(Product.EntityId, OwnedBy(DemoTenants.Admin))).First();
        var before = (await (await stack.Admin.GetAsync(DataUrl(Product.EntityId, foreign))).Json()).GetRawText();
        var missing = await (await stack.Alice.PatchJson(DataUrl(Product.EntityId, Guid.CreateVersion7()), """{"stock":1}""")).Problem(HttpStatusCode.NotFound);

        foreach (var body in new[] { """{"stock":123456}""", $$"""{"ownerId":"{{DemoTenants.Alice}}"}""", """{"name":"Taken over"}""" })
            Assert.Equal(missing, await (await stack.Alice.PatchJson(DataUrl(Product.EntityId, foreign), body)).Problem(HttpStatusCode.NotFound));

        Assert.Equal(before, (await (await stack.Admin.GetAsync(DataUrl(Product.EntityId, foreign))).Json()).GetRawText());
    }

    [Fact]
    public async Task Sales_HandingOwnProductToSomeoneElse_Is403_AndRolledBack()
    {
        var own = (await stack.Admin.Ids(Product.EntityId, OwnedBy(DemoTenants.Alice))).First();
        var before = (await (await stack.Admin.GetAsync(DataUrl(Product.EntityId, own))).Json()).GetRawText();

        var detail = await (await stack.Alice.PatchJson(DataUrl(Product.EntityId, own), $$"""{"ownerId":"{{DemoTenants.Bob}}","stock":1}"""))
            .Problem(HttpStatusCode.Forbidden);
        Assert.Contains("outside your write permissions", detail);

        Assert.Equal(before, (await (await stack.Admin.GetAsync(DataUrl(Product.EntityId, own))).Json()).GetRawText());
        Assert.Contains(own, await stack.Admin.Ids(Product.EntityId, OwnedBy(DemoTenants.Alice)));
    }

    [Fact]
    public async Task Sales_Delete_IsDenied_ForOwnAndForeignProducts()
    {
        var own = (await stack.Admin.Ids(Product.EntityId, OwnedBy(DemoTenants.Alice))).First();
        var foreign = (await stack.Admin.Ids(Product.EntityId, OwnedBy(DemoTenants.Admin))).First();
        await (await stack.Alice.DeleteAsync(DataUrl(Product.EntityId, own))).Problem(HttpStatusCode.Forbidden);
        await (await stack.Alice.DeleteAsync(DataUrl(Product.EntityId, foreign))).Problem(HttpStatusCode.Forbidden);
        await (await stack.Admin.GetAsync(DataUrl(Product.EntityId, own))).Json();
        await (await stack.Admin.GetAsync(DataUrl(Product.EntityId, foreign))).Json();
    }

    [Fact]
    public async Task Sales_PatchOwnProduct_Succeeds()
    {
        var t = new Tenant(stack);
        var alice = Guid.CreateVersion7();
        var own = await t.ProductAsync("Own", alice, stock: 1);
        var patched = await (await t.As(alice, SampleRoles.Sales).PatchJson(DataUrl(Product.EntityId, own), """{"stock":5}""")).Json();
        Assert.Equal(5, patched.GetProperty("Stock").GetInt32());
        Assert.Equal(5, (await t.GetAsync(Product.EntityId, own)).GetProperty("Stock").GetInt32());
    }

    [Fact]
    public async Task ObjectOnlyRead_SeesOnlyOwnRows_ForeignIsIndistinguishableFromMissing()
    {
        var client = stack.Client(DemoTenants.Alice, DemoTenants.TenantA, TestRoles.OwnProducts);
        var expected = await stack.Admin.Ids(Product.EntityId, OwnedBy(DemoTenants.Alice));
        Assert.Equal(20, expected.Count);
        Assert.Equal(expected, await client.Ids(Product.EntityId));

        // A filter cannot widen the row set.
        Assert.Equal(expected, await client.Ids(Product.EntityId, """{"filter":{"or":[{"const":true},{"field":"OwnerId","op":"isNotNull"}]}}"""));
        Assert.Empty(await client.Ids(Product.EntityId, OwnedBy(DemoTenants.Admin)));

        var foreign = (await stack.Admin.Ids(Product.EntityId, OwnedBy(DemoTenants.Admin))).First();
        var missing = await (await client.GetAsync(DataUrl(Product.EntityId, Guid.CreateVersion7()))).Problem(HttpStatusCode.NotFound);
        Assert.Equal(missing, await (await client.GetAsync(DataUrl(Product.EntityId, foreign))).Problem(HttpStatusCode.NotFound));
        Assert.Equal(missing, await (await client.PatchJson(DataUrl(Product.EntityId, foreign), """{"stock":1}""")).Problem(HttpStatusCode.NotFound));

        var lookup = await (await client.GetAsync(LookupUrl(Product.EntityId))).Json();
        Assert.Equal(expected, lookup.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("Id").GetGuid()).ToHashSet());
    }
}
