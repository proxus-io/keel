using Keel.AspNetCore;
using Keel.Data.Postgres;
using Keel.Runtime;
using Keel.Security;
using Microsoft.Extensions.DependencyInjection;
using static Keel.Integration.Tests.Http;

namespace Keel.Integration.Tests;

/// <summary>
/// Entity logic, validation and the session behind the generic endpoints: hooks, trusted logic changes (member writes only),
/// the 400 <c>errors</c> shape, [Unique] / [RuleCriteria], calculated members, <c>/new</c> defaults and system sessions.
/// </summary>
public sealed class BusinessLogicTests(KeelStack stack)
{
    private static string ProductBody(string sku, decimal price = 10m, decimal cost = 4m, string extra = "") =>
        $$"""{"name":"N","sku":"{{sku}}","price":{{Inv(price)}},"cost":{{Inv(cost)}}{{extra}}}""";

    private async Task<Guid> WarehouseAsync(Tenant t) =>
        (await (await t.Manager.PostJson(DataUrl(Warehouse.EntityId), """{"name":"Main","code":"MAIN"}""")).Json(HttpStatusCode.Created))
        .GetProperty("Id").GetGuid();

    private static string Movement(Guid product, Guid warehouse, int quantity) =>
        $$"""{"productId":"{{product}}","warehouseId":"{{warehouse}}","quantity":{{quantity}}}""";

    private static async Task<int> Stock(Tenant t, Guid product) => (await t.GetAsync(Product.EntityId, product)).GetProperty("Stock").GetInt32();

    [Fact]
    public async Task Create_RunsOnCreatedAndOnSaving_AndReturnsCalculated()
    {
        var t = new Tenant(stack);
        var created = await (await t.Manager.PostJson(DataUrl(Product.EntityId), ProductBody("C-1", 12m, 5m))).Json(HttpStatusCode.Created);
        Assert.Equal(t.ManagerId, created.GetProperty("OwnerId").GetGuid());       // OnCreated
        Assert.Equal(0, created.GetProperty("Status").GetInt32());                   // Draft
        Assert.NotEqual(JsonValueKind.Null, created.GetProperty("UpdatedAt").ValueKind); // OnSaving (ReadOnly member: trusted)
        var row = await t.GetAsync(Product.EntityId, created.GetProperty("Id").GetGuid());
        Assert.Equal(7m, row.GetProperty("Margin").GetDecimal());
    }

    [Fact]
    public async Task New_ReturnsDefaultsAfterOnCreated_WithoutStoringAnything()
    {
        var t = new Tenant(stack);
        var fresh = await (await t.Manager.GetAsync(DataUrl(Product.EntityId) + "/new")).Json();
        Assert.Equal(t.ManagerId, fresh.GetProperty("OwnerId").GetGuid());
        Assert.Equal(0, fresh.GetProperty("Status").GetInt32());
        Assert.False(fresh.TryGetProperty("Id", out _));
        Assert.Empty(await t.Manager.Ids(Product.EntityId));

        Assert.Equal(HttpStatusCode.Forbidden, (await stack.Victor.GetAsync(DataUrl(Product.EntityId) + "/new")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stack.Admin.GetAsync(DataUrl("Inventory.Nope") + "/new")).StatusCode);
    }

    [Fact]
    public async Task ValidationErrors_AreKeyedByMember()
    {
        var t = new Tenant(stack);
        var problem = await (await t.Manager.PostJson(DataUrl(Product.EntityId), ProductBody("V-1", 3m, 5m))).Json(HttpStatusCode.BadRequest);
        Assert.Equal(400, problem.GetProperty("status").GetInt32());
        Assert.Equal("The price must not be below the cost (unless the product is discontinued).",
            problem.GetProperty("errors").GetProperty("Price")[0].GetString());
        Assert.Empty(await t.Manager.Ids(Product.EntityId));

        // Several failures are reported together.
        await t.ProductAsync("V2", t.ManagerId);
        var many = await (await t.Manager.PostJson(DataUrl(Product.EntityId), ProductBody("V2-sku", 1m, 2m))).Json(HttpStatusCode.BadRequest);
        var errors = many.GetProperty("errors");
        Assert.True(errors.TryGetProperty("Price", out _) && errors.TryGetProperty("Sku", out _));
        Assert.Equal("One or more validation errors occurred.", many.GetProperty("detail").GetString());

        // Discontinued products may be sold below cost.
        await (await t.Manager.PostJson(DataUrl(Product.EntityId), ProductBody("V-3", 3m, 5m, ",\"status\":\"Discontinued\""))).Json(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Unique_IsTenantScoped_WithAFriendlyMessage_ThatLeaksNothing()
    {
        var t = new Tenant(stack);
        var first = await t.ProductAsync("U1", t.ManagerId);
        var problem = await (await t.Manager.PostJson(DataUrl(Product.EntityId), ProductBody("U1-sku"))).Json(HttpStatusCode.BadRequest);
        Assert.Equal(["Another product already uses this SKU."], problem.GetProperty("errors").GetProperty("Sku").EnumerateArray().Select(e => e.GetString()));
        Assert.DoesNotContain(first.ToString(), problem.GetRawText(), StringComparison.OrdinalIgnoreCase);

        var other = new Tenant(stack);
        await (await other.Manager.PostJson(DataUrl(Product.EntityId), ProductBody("U1-sku"))).Json(HttpStatusCode.Created);

        // PATCH to a taken value; and a no-op PATCH of the own value is fine.
        var second = await t.ProductAsync("U2", t.ManagerId);
        await (await t.Manager.PatchJson(DataUrl(Product.EntityId, second), """{"sku":"U1-sku"}""")).Json(HttpStatusCode.BadRequest);
        await (await t.Manager.PatchJson(DataUrl(Product.EntityId, second), """{"sku":"U2-sku"}""")).Json();
    }

    [Fact]
    public async Task ReadOnlyMembers_StayClosedToBodies_WhileLogicSetsThem()
    {
        var t = new Tenant(stack);
        var id = await t.ProductAsync("RO", t.ManagerId);
        var before = (await t.GetAsync(Product.EntityId, id)).GetProperty("UpdatedAt").GetDateTimeOffset();
        Assert.Equal("Field 'UpdatedAt' is read-only.",
            await (await t.Manager.PatchJson(DataUrl(Product.EntityId, id), """{"updatedAt":"2000-01-01T00:00:00Z"}""")).Problem(HttpStatusCode.Forbidden));
        var patched = await (await t.Manager.PatchJson(DataUrl(Product.EntityId, id), """{"name":"Renamed"}""")).Json();
        Assert.True(patched.GetProperty("UpdatedAt").GetDateTimeOffset() >= before);
    }

    [Fact]
    public async Task CalculatedMembers_AreHidden_WhenADependencyIsUnreadable()
    {
        var t = new Tenant(stack);
        var alice = Guid.CreateVersion7();
        var id = await t.ProductAsync("Calc", alice, price: 10m, cost: 6m);
        var row = await (await t.As(alice, SampleRoles.Sales).GetAsync(DataUrl(Product.EntityId, id))).Json();
        Assert.False(row.TryGetProperty("Cost", out _));
        Assert.False(row.TryGetProperty("Margin", out _));
        var meta = await (await t.As(alice, SampleRoles.Sales).GetAsync("/api/meta")).Json();
        Assert.DoesNotContain("Inventory.Product.Margin", meta.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(4m, (await t.GetAsync(Product.EntityId, id)).GetProperty("Margin").GetDecimal());
    }

    [Fact]
    public async Task StockMovements_UpdateStock_InTheSameTransaction()
    {
        var t = new Tenant(stack);
        var product = await t.ProductAsync("Stocked", t.ManagerId, stock: 5);
        var warehouse = await WarehouseAsync(t);

        var movement = await (await t.Manager.PostJson(DataUrl(StockMovement.EntityId), Movement(product, warehouse, 7))).Json(HttpStatusCode.Created);
        Assert.Equal(12, await Stock(t, product));
        var movementId = movement.GetProperty("Id").GetGuid();

        // [RuleCriteria] keyed by member; nothing written.
        var zero = await (await t.Manager.PostJson(DataUrl(StockMovement.EntityId), Movement(product, warehouse, 0))).Json(HttpStatusCode.BadRequest);
        Assert.Equal("A stock movement must move at least one unit.", zero.GetProperty("errors").GetProperty("Quantity")[0].GetString());
        Assert.Equal(12, await Stock(t, product));

        // Booked movements are immutable (object-level error).
        var change = await (await t.Manager.PatchJson(DataUrl(StockMovement.EntityId, movementId), """{"quantity":1}""")).Json(HttpStatusCode.BadRequest);
        Assert.True(change.GetProperty("errors").TryGetProperty("", out _));

        Assert.Equal(HttpStatusCode.NoContent, (await t.Manager.DeleteAsync(DataUrl(StockMovement.EntityId, movementId))).StatusCode);
        Assert.Equal(5, await Stock(t, product));
    }

    [Fact]
    public async Task LogicChanges_AreTrustedForMemberWrites_Only()
    {
        var t = new Tenant(stack);
        var product = await t.ProductAsync("Trusted", t.ManagerId, stock: 1);
        var warehouse = await WarehouseAsync(t);
        var clerk = t.As(Guid.CreateVersion7(), TestRoles.StockClerk);

        // The clerk may not write Stock directly ...
        Assert.Equal("Field 'Stock' is not writable.",
            await (await clerk.PatchJson(DataUrl(Product.EntityId, product), """{"stock":100}""")).Problem(HttpStatusCode.Forbidden));
        // ... but booking a movement changes it through StockMovementLogic.
        await (await clerk.PostJson(DataUrl(StockMovement.EntityId), Movement(product, warehouse, 3))).Json(HttpStatusCode.Created);
        Assert.Equal(4, await Stock(t, product));

        // Logic runs with the caller's permissions: a caller who cannot read the product cannot reference it, and the logic cannot
        // load it either, so deleting a movement booked by someone else is vetoed (stock unchanged).
        var blind = t.As(Guid.CreateVersion7(), TestRoles.StockBlind);
        Assert.Equal("A referenced object does not exist or is still referenced.",
            await (await blind.PostJson(DataUrl(StockMovement.EntityId), Movement(product, warehouse, 2))).Problem(HttpStatusCode.BadRequest));
        var created = await (await t.Manager.PostJson(DataUrl(StockMovement.EntityId), Movement(product, warehouse, 2))).Json(HttpStatusCode.Created);
        Assert.Equal(6, await Stock(t, product));
        var veto = await (await blind.DeleteAsync(DataUrl(StockMovement.EntityId, created.GetProperty("Id").GetGuid()))).Json(HttpStatusCode.BadRequest);
        Assert.Equal("The product of this movement is not available.", veto.GetProperty("errors").GetProperty("")[0].GetString());
        Assert.Equal(6, await Stock(t, product));
    }

    [Fact]
    public async Task Movement_ForAProductOfAnotherTenant_FailsAndChangesNothing()
    {
        var t = new Tenant(stack);
        var warehouse = await WarehouseAsync(t);
        var other = new Tenant(stack);
        var foreign = await other.ProductAsync("Foreign", other.ManagerId, stock: 9);
        var response = await t.Manager.PostJson(DataUrl(StockMovement.EntityId), Movement(foreign, warehouse, 5));
        Assert.False(response.IsSuccessStatusCode);
        Assert.Equal(9, await Stock(other, foreign));
        Assert.Empty(await t.Manager.Ids(StockMovement.EntityId));
    }

    [Fact]
    public async Task Session_TracksChanges_AndWritesOnlyChangedMembers()
    {
        var t = new Tenant(stack);
        var id = await t.ProductAsync("Session", t.ManagerId, price: 10m, cost: 4m);
        var runtime = stack.Factory.Services.GetRequiredService<KeelRuntime>();
        var user = new CurrentUser(t.ManagerId, t.Id, "manager", [SampleRoles.Manager]);

        await using (var session = runtime.OpenSession(user))
        {
            var product = (await session.GetAsync<Product>(id))!;
            Assert.Same(product, await session.GetAsync<Product>(id)); // identity map
            product.Name = "Changed";
            await session.CommitAsync();
            Assert.Equal(1, session.Affected);
        }
        var row = await t.GetAsync(Product.EntityId, id);
        Assert.Equal(("Changed", 10m), (row.GetProperty("Name").GetString(), row.GetProperty("Price").GetDecimal()));

        await using (var session = runtime.OpenSession(user))
        {
            _ = await session.GetAsync<Product>(id);
            await session.CommitAsync();
            Assert.Equal(0, session.Affected); // unchanged ⇒ no UPDATE (and no UpdatedAt stamp)
        }

        // Other tenants are invisible to sessions as well.
        var other = new Tenant(stack);
        await using (var session = runtime.OpenSession(new CurrentUser(other.ManagerId, other.Id, "m", [SampleRoles.Manager])))
            Assert.Null(await session.GetAsync<Product>(id));
    }

    [Fact]
    public async Task SystemSession_RequiresAReason_AndStaysInItsTenant()
    {
        var t = new Tenant(stack);
        var id = await t.ProductAsync("Sys", t.ManagerId, price: 10m, cost: 4m);
        var runtime = stack.Factory.Services.GetRequiredService<KeelRuntime>();
        Assert.Throws<ArgumentException>(() => runtime.CreateSystemSession(t.Id, " "));

        await using (var system = runtime.CreateSystemSession(t.Id, "integration test: nightly repricing"))
        {
            Assert.True(system.IsSystem);
            var product = (await system.GetAsync<Product>(id))!;
            Assert.Equal(4m, product.Cost); // system code sees every member
            product.Price = 20m;
            await system.CommitAsync();
        }
        Assert.Equal(20m, (await t.GetAsync(Product.EntityId, id)).GetProperty("Price").GetDecimal());

        await using (var foreign = runtime.CreateSystemSession(Guid.CreateVersion7(), "integration test: isolation"))
            Assert.Null(await foreign.GetAsync<Product>(id));
    }

    [Fact]
    public async Task FailedCommit_RollsBackEverything()
    {
        var t = new Tenant(stack);
        var id = await t.ProductAsync("Rollback", t.ManagerId, price: 10m, cost: 4m);
        var runtime = stack.Factory.Services.GetRequiredService<KeelRuntime>();
        await using var session = runtime.OpenSession(new CurrentUser(t.ManagerId, t.Id, "manager", [SampleRoles.Manager]));
        var product = (await session.GetAsync<Product>(id, forUpdate: true))!;
        product.Name = "Should not stick";
        var extra = session.Create<Product>();
        extra.Name = "Extra";
        extra.Sku = "Rollback-sku"; // duplicate ⇒ validation fails for the whole unit of work
        var ex = await Assert.ThrowsAsync<KeelValidationException>(async () => await session.CommitAsync());
        Assert.Contains("Another product already uses this SKU.", ex.Errors[""][0], StringComparison.Ordinal);
        var row = await t.GetAsync(Product.EntityId, id);
        Assert.Equal("Rollback", row.GetProperty("Name").GetString());
        Assert.Single(await t.Manager.Ids(Product.EntityId));
    }
}
