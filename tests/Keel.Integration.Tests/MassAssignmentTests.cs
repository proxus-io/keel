using static Keel.Integration.Tests.Http;

namespace Keel.Integration.Tests;

/// <summary>(6) Mass assignment: bodies can only set members the caller may write; the tenant and the key cannot be
/// assigned through a body; nothing is written when a body is rejected.</summary>
public sealed class MassAssignmentTests(KeelStack stack)
{
    private static string ProductBody(Guid owner, string extra = "") =>
        $$"""{"name":"P","sku":"S","price":1,"cost":1,"ownerId":"{{owner}}"{{extra}}}""";

    [Theory]
    [InlineData("bogus")]
    [InlineData("tenant_id")]
    [InlineData("tenantId")]
    [InlineData("TenantId")]
    [InlineData("Category.Name")]
    [InlineData("id ")]
    public async Task UnknownMember_Is400_AndNothingIsCreated(string name)
    {
        var t = new Tenant(stack);
        var other = Guid.CreateVersion7();
        var body = ProductBody(t.ManagerId, $",\"{name}\":\"{other}\"");
        Assert.Equal(string.Format(UnknownField, name), await (await t.Manager.PostJson(DataUrl(Product.EntityId), body)).Problem(HttpStatusCode.BadRequest));
        Assert.Empty(await t.Manager.Ids(Product.EntityId));
    }

    [Fact]
    public async Task TenantInBody_CannotMoveAnObject()
    {
        var t = new Tenant(stack);
        var id = await t.ProductAsync("Stay", t.ManagerId);
        foreach (var name in new[] { "tenant_id", "tenantId", "TenantId" })
            Assert.Equal(string.Format(UnknownField, name),
                await (await t.Manager.PatchJson(DataUrl(Product.EntityId, id), $$"""{"{{name}}":"{{DemoTenants.TenantB}}"}""")).Problem(HttpStatusCode.BadRequest));
        await t.GetAsync(Product.EntityId, id);
        Assert.DoesNotContain(id, await stack.Bob.Ids(Product.EntityId));
    }

    [Fact]
    public async Task ReadOnlyMember_Is403_OnCreateAndUpdate()
    {
        var t = new Tenant(stack);
        var stamp = "\"2001-01-01T00:00:00Z\"";
        Assert.Equal("Field 'UpdatedAt' is read-only.",
            await (await t.Manager.PostJson(DataUrl(Product.EntityId), ProductBody(t.ManagerId, $",\"updatedAt\":{stamp}"))).Problem(HttpStatusCode.Forbidden));
        Assert.Empty(await t.Manager.Ids(Product.EntityId));

        var id = await t.ProductAsync("P", t.ManagerId);
        var before = (await t.GetAsync(Product.EntityId, id)).GetRawText();
        Assert.Equal("Field 'UpdatedAt' is read-only.",
            await (await t.Manager.PatchJson(DataUrl(Product.EntityId, id), $$"""{"stock":3,"UpdatedAt":{{stamp}}}""")).Problem(HttpStatusCode.Forbidden));
        Assert.Equal(before, (await t.GetAsync(Product.EntityId, id)).GetRawText());
    }

    [Fact]
    public async Task NonWritableMember_Is403_OnCreateAndUpdate()
    {
        var t = new Tenant(stack);
        var clerk = t.As(Guid.CreateVersion7(), TestRoles.Clerk);
        Assert.Equal("Field 'Price' is not writable.",
            await (await clerk.PostJson(DataUrl(Product.EntityId), ProductBody(t.ManagerId))).Problem(HttpStatusCode.Forbidden));
        Assert.Empty(await t.Manager.Ids(Product.EntityId));
        var id = await t.ProductAsync("P", t.ManagerId, price: 5m);

        Assert.Equal("Field 'Price' is not writable.",
            await (await clerk.PatchJson(DataUrl(Product.EntityId, id), """{"stock":2,"price":999}""")).Problem(HttpStatusCode.Forbidden));
        var stored = await t.GetAsync(Product.EntityId, id);
        Assert.Equal(5m, stored.GetProperty("Price").GetDecimal());
        Assert.Equal(0, stored.GetProperty("Stock").GetInt32());
        Assert.Equal(7, (await (await clerk.PatchJson(DataUrl(Product.EntityId, id), """{"stock":7}""")).Json()).GetProperty("Stock").GetInt32());
    }

    [Fact]
    public async Task ReadOnlyRole_CannotCreateOrPatch()
    {
        var t = new Tenant(stack);
        var id = await t.ProductAsync("P", t.ManagerId);
        var viewer = t.As(Guid.CreateVersion7(), SampleRoles.Viewer);
        await (await viewer.PostJson(DataUrl(Product.EntityId), ProductBody(t.ManagerId))).Problem(HttpStatusCode.Forbidden);
        await (await viewer.PatchJson(DataUrl(Product.EntityId, id), """{"stock":1}""")).Problem(HttpStatusCode.Forbidden);
        await (await viewer.DeleteAsync(DataUrl(Product.EntityId, id))).Problem(HttpStatusCode.Forbidden);
        Assert.Single(await t.Manager.Ids(Product.EntityId));
    }

    [Theory]
    [InlineData("id")]
    [InlineData("Id")]
    public async Task KeyInUpdateBody_Is400_AndNothingChanges(string name)
    {
        var t = new Tenant(stack);
        var id = await t.ProductAsync("P", t.ManagerId);
        var before = (await t.GetAsync(Product.EntityId, id)).GetRawText();
        foreach (var value in new[] { Guid.CreateVersion7(), id })
            Assert.Equal("Field 'Id' cannot be changed: the key is taken from the URL.",
                await (await t.Manager.PatchJson(DataUrl(Product.EntityId, id), $$"""{"{{name}}":"{{value}}","stock":9}""")).Problem(HttpStatusCode.BadRequest));
        Assert.Equal(before, (await t.GetAsync(Product.EntityId, id)).GetRawText());
    }

    [Fact]
    public async Task ClientChosenKey_OfAnotherTenantsObject_IsNoOracleAndTouchesNothing()
    {
        var foreign = (await stack.Admin.Ids(Product.EntityId)).First();
        var before = (await (await stack.Admin.GetAsync(DataUrl(Product.EntityId, foreign))).Json()).GetRawText();
        var t = new Tenant(stack);
        // Keys are (tenant_id, id): reusing another tenant's id neither conflicts (no existence oracle) nor touches its row.
        var created = await (await t.Manager.PostJson(DataUrl(Product.EntityId), ProductBody(t.ManagerId, $",\"id\":\"{foreign}\""))).Json(HttpStatusCode.Created);
        Assert.Equal(foreign, created.GetProperty("Id").GetGuid());
        Assert.Equal(before, (await (await stack.Admin.GetAsync(DataUrl(Product.EntityId, foreign))).Json()).GetRawText());
        // A duplicate key in the SAME tenant is a conflict.
        await (await t.Manager.PostJson(DataUrl(Product.EntityId), ProductBody(t.ManagerId, $",\"id\":\"{foreign}\""))).Problem(HttpStatusCode.Conflict);
    }
}
