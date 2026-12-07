using static Keel.Integration.Tests.Http;

namespace Keel.Integration.Tests;

/// <summary>
/// Stage A: (1) a created object must lie inside the caller's object scope (write predicate when writes are object-restricted,
/// read predicate when reads are), checked on the RETURNING row inside the transaction; (2) every reference supplied on create or
/// update must point to an object the caller may read — otherwise the same 400 as a missing reference (no existence oracle);
/// (5) the SalesRep demo role sees only its own products.
/// </summary>
public sealed class WriteScopeTests(KeelStack stack)
{
    private const string OutOfScope = "The new object is outside your permitted scope.";

    private static string ProductBody(string sku, Guid owner, Guid? category = null, string status = "Active") =>
        $$"""{"name":"{{sku}}","sku":"{{sku}}","price":5,"ownerId":"{{owner}}","status":"{{status}}"{{(category is { } c ? $",\"categoryId\":\"{c}\"" : "")}}}""";

    private static async Task<int> CountBySku(Tenant t, string sku) =>
        (await t.Manager.Ids(Product.EntityId, $$$"""{"filter":{"field":"Sku","op":"eq","value":"{{{sku}}}"}}""")).Count;

    [Theory]
    [InlineData(SampleRoles.Sales)]       // type-level Read, object-level Write
    [InlineData(SampleRoles.SalesRep)]    // object-level Read and Write
    [InlineData(TestRoles.OwnProducts)]   // object-level Read and Write, no Create ⇒ 403 before any check
    public async Task Creating_an_object_outside_the_callers_scope_is_403_and_rolled_back(string role)
    {
        var t = new Tenant(stack);
        var me = Guid.CreateVersion7();
        var client = t.As(me, role);
        var sku = "scope-" + Guid.NewGuid().ToString("N")[..8];
        var detail = await (await client.PostJson(DataUrl(Product.EntityId), ProductBody(sku, t.ManagerId))).Problem(HttpStatusCode.Forbidden);
        Assert.Equal(0, await CountBySku(t, sku));
        if (role == TestRoles.OwnProducts)
        {
            Assert.Equal("Creating 'Product' is not allowed.", detail);
            return;
        }
        Assert.Equal(OutOfScope, detail);
        var created = await (await client.PostJson(DataUrl(Product.EntityId), ProductBody(sku, me))).Json(HttpStatusCode.Created);
        Assert.Equal(me, created.GetProperty("OwnerId").GetGuid());
        Assert.Equal(1, await CountBySku(t, sku));
    }

    [Fact]
    public async Task Object_write_denies_also_constrain_creation()
    {
        var t = new Tenant(stack);
        var client = t.As(Guid.CreateVersion7(), TestRoles.NoDiscontinued);
        var sku = "deny-" + Guid.NewGuid().ToString("N")[..8];
        Assert.Equal(OutOfScope, await (await client.PostJson(DataUrl(Product.EntityId), ProductBody(sku, t.ManagerId, status: "Discontinued")))
            .Problem(HttpStatusCode.Forbidden));
        Assert.Equal(0, await CountBySku(t, sku));
        await (await client.PostJson(DataUrl(Product.EntityId), ProductBody(sku, t.ManagerId, status: "Draft"))).Json(HttpStatusCode.Created);
    }

    [Fact]
    public async Task References_to_unreadable_objects_fail_exactly_like_missing_ones()
    {
        var t = new Tenant(stack);
        var visible = await t.CategoryAsync("Tools", TestRoles.PublicCategoryCode);
        var hidden = await t.CategoryAsync("Garden", "GAR");
        var foreign = (await stack.Admin.Ids(Category.EntityId)).First();
        var clerk = t.As(Guid.CreateVersion7(), TestRoles.CatalogClerk);
        string Sku() => "fk-" + Guid.NewGuid().ToString("N")[..8];

        // Create.
        var missingMessage = await (await clerk.PostJson(DataUrl(Product.EntityId), ProductBody(Sku(), t.ManagerId, Guid.CreateVersion7())))
            .Problem(HttpStatusCode.BadRequest);
        Assert.Equal(Keel.Runtime.KeelQueryException.MissingReferenceMessage, missingMessage);
        var hiddenSku = Sku();
        Assert.Equal(missingMessage, await (await clerk.PostJson(DataUrl(Product.EntityId), ProductBody(hiddenSku, t.ManagerId, hidden)))
            .Problem(HttpStatusCode.BadRequest));
        Assert.Equal(missingMessage, await (await clerk.PostJson(DataUrl(Product.EntityId), ProductBody(Sku(), t.ManagerId, foreign)))
            .Problem(HttpStatusCode.BadRequest));
        Assert.Equal(0, await CountBySku(t, hiddenSku));
        var product = (await (await clerk.PostJson(DataUrl(Product.EntityId), ProductBody(Sku(), t.ManagerId, visible)))
            .Json(HttpStatusCode.Created)).GetProperty("Id").GetGuid();
        await (await clerk.PostJson(DataUrl(Product.EntityId), ProductBody(Sku(), t.ManagerId))).Json(HttpStatusCode.Created);

        // Update: same message for missing and hidden; nothing changes.
        string Patch(Guid category) => $$"""{"categoryId":"{{category}}"}""";
        Assert.Equal(missingMessage, await (await clerk.PatchJson(DataUrl(Product.EntityId, product), Patch(Guid.CreateVersion7())))
            .Problem(HttpStatusCode.BadRequest));
        Assert.Equal(missingMessage, await (await clerk.PatchJson(DataUrl(Product.EntityId, product), Patch(hidden)))
            .Problem(HttpStatusCode.BadRequest));
        Assert.Equal(visible, (await t.GetAsync(Product.EntityId, product)).GetProperty("CategoryId").GetGuid());
        // A missing object stays 404 whatever the body references.
        await (await clerk.PatchJson(DataUrl(Product.EntityId, Guid.CreateVersion7()), Patch(hidden))).Problem(HttpStatusCode.NotFound);
        await (await clerk.PatchJson(DataUrl(Product.EntityId, product), """{"categoryId":null}""")).Json();
        await (await clerk.PatchJson(DataUrl(Product.EntityId, product), Patch(visible))).Json();

        // The manager (type-level Category read) may reference any category of the tenant.
        await (await t.Manager.PatchJson(DataUrl(Product.EntityId, product), Patch(hidden))).Json();
    }

    [Fact]
    public async Task SalesRep_sees_and_edits_only_own_products_in_the_seeded_tenant()
    {
        var sam = stack.Client(DemoTenants.Sam, DemoTenants.TenantA, SampleRoles.SalesRep);
        var rows = await sam.AllRows(Product.EntityId);
        Assert.Equal(10, rows.Count);
        Assert.All(rows, r =>
        {
            Assert.Equal(DemoTenants.Sam, r.GetProperty("OwnerId").GetGuid());
            Assert.False(r.TryGetProperty("Cost", out _));
            Assert.True(r.TryGetProperty("Category.Name", out _) || r.GetProperty("CategoryId").ValueKind == JsonValueKind.Null);
        });
        var alices = (await stack.Admin.Ids(Product.EntityId, $$$"""{"filter":{"field":"OwnerId","op":"eq","value":"{{{DemoTenants.Alice}}}"}}""")).First();
        var notFound = await (await sam.GetAsync(DataUrl(Product.EntityId, Guid.CreateVersion7()))).Problem(HttpStatusCode.NotFound);
        Assert.Equal(notFound, await (await sam.GetAsync(DataUrl(Product.EntityId, alices))).Problem(HttpStatusCode.NotFound));
        var lookup = await (await sam.GetAsync(LookupUrl(Product.EntityId))).Json();
        Assert.Equal(10, lookup.GetProperty("items").GetArrayLength());
        var total = await (await sam.PostJson(QueryUrl(Product.EntityId), """{"aggregates":[{"field":"Id","fn":"count"}]}""")).Json();
        Assert.Equal(10, total.Groups().Single().GetProperty("count").GetInt64());
    }
}
