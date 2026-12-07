using System.Text;
using static Keel.Integration.Tests.Http;

namespace Keel.Integration.Tests;

/// <summary>
/// Security review finding core-1: permission predicates over a reference path ("Category.Code") are evaluated over TRUE data, also
/// when the caller cannot read the reference target. Before the fix every reference join carried the target's read predicate, so an
/// unreadable target projected NULL and an object deny over it never matched (and a null-check allow matched too much). Client criteria
/// keep using the caller's view (an unreadable reference cannot be filtered on). Covered: query, get, PATCH, DELETE, insert scope,
/// links, export, lookup, history, collection queries / criteria, <c>$counts</c> and the explain probe.
/// </summary>
public sealed class ReferencePermissionTests(KeelStack stack)
{
    private static string CollectionUrl(string entity, Guid id, string name, string verb = "query") =>
        $"/api/data/{entity}/{id}/collections/{name}/{verb}";

    private static string ExportUrl(string entity) => $"/api/data/{entity}/export?format=csv";

    private static async Task<Guid> Create(HttpClient client, string entity, string body) =>
        (await (await client.PostJson(DataUrl(entity), body)).Json(HttpStatusCode.Created)).GetProperty("Id").GetGuid();

    private sealed record Data(Tenant T, Guid Secret, Guid Other, Guid NoCode, Guid PSecret, Guid POther, Guid PNone, Guid PNoCode,
        Guid WSecret, Guid WOther, Guid Tag);

    private async Task<Data> SeedAsync()
    {
        var t = new Tenant(stack);
        var secret = await t.CategoryAsync("Secret", TestRoles.SecretCode);
        var other = await t.CategoryAsync("Other", "OTH");
        var noCode = await t.CategoryAsync("NoCode");
        var pSecret = await t.ProductAsync("p-secret", t.ManagerId, category: secret);
        var pOther = await t.ProductAsync("p-other", t.ManagerId, category: other);
        var pNone = await t.ProductAsync("p-none", t.ManagerId);
        var pNoCode = await t.ProductAsync("p-nocode", t.ManagerId, category: noCode);
        var wSecret = await Create(t.Manager, Warehouse.EntityId, $$"""{"name":"Vault","code":"{{TestRoles.SecretCode}}"}""");
        var wOther = await Create(t.Manager, Warehouse.EntityId, """{"name":"Main","code":"MAIN"}""");
        var tag = await Create(t.Manager, Tag.EntityId, """{"name":"Eco","color":"green"}""");
        return new Data(t, secret, other, noCode, pSecret, pOther, pNone, pNoCode, wSecret, wOther, tag);
    }

    private static async Task<HashSet<Guid>> LookupIds(HttpClient client) =>
        [.. (await (await client.GetAsync(LookupUrl(Product.EntityId))).Json()).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("Id").GetGuid())];

    private static async Task<string> ExportCsv(HttpClient client)
    {
        var response = await client.PostJson(ExportUrl(Product.EntityId), """{"select":["Name"]}""");
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, Encoding.UTF8.GetString(bytes));
        return Encoding.UTF8.GetString(bytes);
    }

    private static async Task<JsonElement> ExplainObject(HttpClient admin, string role, Guid id, string op = "read") =>
        (await (await admin.PostJson("/api/security/explain",
            $$"""{"roles":["{{role}}"],"entityId":"{{Product.EntityId}}","operation":"{{op}}","objectId":"{{id}}"}""")).Json()).GetProperty("object");

    [Theory]
    [InlineData(TestRoles.SecretDeny)]
    [InlineData(TestRoles.BlindDeny)]
    public async Task Object_deny_over_a_reference_to_an_unreadable_target_still_hides_the_object(string role)
    {
        var d = await SeedAsync();
        var client = d.T.As(Guid.CreateVersion7(), role);
        var visible = new HashSet<Guid> { d.POther, d.PNone, d.PNoCode };

        Assert.True((await client.Ids(Product.EntityId)).SetEquals(visible));          // before the fix: p-secret included
        Assert.True((await LookupIds(client)).SetEquals(visible));
        var csv = await ExportCsv(client);
        Assert.DoesNotContain("p-secret", csv, StringComparison.Ordinal);
        Assert.Contains("p-other", csv, StringComparison.Ordinal);
        var groups = await (await client.PostJson(QueryUrl(Product.EntityId), """{"aggregates":[{"field":"Name","fn":"count"}]}""")).Json();
        Assert.Equal(3, Assert.Single(groups.Groups()).GetProperty("count").GetInt64());

        var missing = await (await client.GetAsync(DataUrl(Product.EntityId, Guid.CreateVersion7()))).Problem(HttpStatusCode.NotFound);
        Assert.Equal(missing, await (await client.GetAsync(DataUrl(Product.EntityId, d.PSecret))).Problem(HttpStatusCode.NotFound));
        await (await client.GetAsync(AuditLeakTests.HistoryUrl(Product.EntityId, d.PSecret))).Problem(HttpStatusCode.NotFound);
        await (await client.GetAsync(AuditLeakTests.HistoryUrl(Product.EntityId, d.POther))).Json();
        await (await client.PatchJson(DataUrl(Product.EntityId, d.PSecret), """{"name":"pwned"}""")).Problem(HttpStatusCode.NotFound);
        await (await client.DeleteAsync(DataUrl(Product.EntityId, d.PSecret))).Problem(HttpStatusCode.NotFound);
        await (await client.PostJson(CollectionUrl(Product.EntityId, d.PSecret, "Tags", "link"), $$"""{"ids":["{{d.Tag}}"]}"""))
            .Problem(HttpStatusCode.NotFound);
        Assert.Equal("p-secret", (await d.T.GetAsync(Product.EntityId, d.PSecret)).GetProperty("Name").GetString());

        // A visible product cannot be moved into (or created in) the hidden category: the target is unreadable (400, as missing).
        await (await client.PatchJson(DataUrl(Product.EntityId, d.POther), $$"""{"categoryId":"{{d.Secret}}"}""")).Problem(HttpStatusCode.BadRequest);
        await (await client.PostJson(DataUrl(Product.EntityId),
            $$"""{"name":"n","sku":"n-sku","price":1,"cost":1,"ownerId":"{{Guid.CreateVersion7()}}","categoryId":"{{d.Secret}}"}""")).Problem(HttpStatusCode.BadRequest);

        // Allowed paths still work: visible products are writable and deletable.
        await (await client.PatchJson(DataUrl(Product.EntityId, d.POther), """{"name":"renamed"}""")).Json();
        await (await client.DeleteAsync(DataUrl(Product.EntityId, d.PNone))).Json(HttpStatusCode.NoContent);

        // The explain probe (true data) and the API agree.
        var admin = d.T.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        Assert.False((await ExplainObject(admin, role, d.PSecret)).GetProperty("readable").GetBoolean());
        Assert.True((await ExplainObject(admin, role, d.POther)).GetProperty("readable").GetBoolean());
    }

    [Fact]
    public async Task Element_deny_over_an_unreadable_reference_applies_to_collections_counts_and_collection_criteria()
    {
        var d = await SeedAsync();
        var hidden = await Create(d.T.Manager, StockMovement.EntityId, $$"""{"productId":"{{d.POther}}","warehouseId":"{{d.WSecret}}","quantity":7}""");
        var shown = await Create(d.T.Manager, StockMovement.EntityId, $$"""{"productId":"{{d.POther}}","warehouseId":"{{d.WOther}}","quantity":3}""");
        var client = d.T.As(Guid.CreateVersion7(), TestRoles.SecretMovements);

        Assert.True((await client.Ids(StockMovement.EntityId)).SetEquals([shown]));
        var rows = (await (await client.PostJson(CollectionUrl(Product.EntityId, d.POther, "Movements"), "{}")).Json()).GetProperty("rows");
        Assert.Equal([shown], rows.EnumerateArray().Select(r => r.GetProperty("Id").GetGuid()));
        var detail = await (await client.GetAsync(DataUrl(Product.EntityId, d.POther))).Json();
        Assert.Equal(1, detail.GetProperty("$counts").GetProperty("Movements").GetInt32());
        var any7 = """{"filter":{"collection":"Movements","op":"any","where":{"field":"Quantity","op":"eq","value":7}}}""";
        Assert.Empty(await client.Ids(Product.EntityId, any7));
        await (await client.GetAsync(DataUrl(StockMovement.EntityId, hidden))).Problem(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Null_check_allow_over_an_unreadable_target_does_not_widen_to_that_target()
    {
        var d = await SeedAsync();
        var client = d.T.As(Guid.CreateVersion7(), TestRoles.NullCodeAllow);
        var granted = new HashSet<Guid> { d.PNone, d.PNoCode };

        Assert.True((await client.Ids(Product.EntityId)).SetEquals(granted)); // before the fix: p-secret included (NULL through the join)
        Assert.True((await LookupIds(client)).SetEquals(granted));
        Assert.DoesNotContain("p-secret", await ExportCsv(client), StringComparison.Ordinal);
        await (await client.GetAsync(DataUrl(Product.EntityId, d.PSecret))).Problem(HttpStatusCode.NotFound);
        await (await client.PatchJson(DataUrl(Product.EntityId, d.PSecret), """{"name":"pwned"}""")).Problem(HttpStatusCode.NotFound);
        await (await client.DeleteAsync(DataUrl(Product.EntityId, d.PSecret))).Problem(HttpStatusCode.NotFound);

        // Granted objects: GET reports write/delete, PATCH works; leaving the scope (into a coded category) is refused (403).
        var own = await (await client.GetAsync(DataUrl(Product.EntityId, d.PNone))).Json();
        Assert.True(own.GetProperty("$canWrite").GetBoolean());
        await (await client.PatchJson(DataUrl(Product.EntityId, d.PNone), """{"name":"renamed"}""")).Json();
        await (await client.PatchJson(DataUrl(Product.EntityId, d.PNone), $$"""{"categoryId":"{{d.Other}}"}""")).Problem(HttpStatusCode.Forbidden);
        // Insert scope: a new product in a coded (readable) category is outside the grant; without category it is inside.
        await (await client.PostJson(DataUrl(Product.EntityId),
            $$"""{"name":"n1","sku":"n1-sku","price":1,"cost":1,"ownerId":"{{Guid.CreateVersion7()}}","categoryId":"{{d.Other}}"}""")).Problem(HttpStatusCode.Forbidden);
        await Create(client, Product.EntityId, $$"""{"name":"n2","sku":"n2-sku","price":1,"cost":1,"ownerId":"{{Guid.CreateVersion7()}}","categoryId":"{{d.NoCode}}"}""");

        var admin = d.T.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        Assert.False((await ExplainObject(admin, TestRoles.NullCodeAllow, d.PSecret)).GetProperty("readable").GetBoolean());
        Assert.True((await ExplainObject(admin, TestRoles.NullCodeAllow, d.PNone)).GetProperty("readable").GetBoolean());
    }

    [Fact]
    public async Task Allow_over_an_unreadable_target_is_evaluated_over_true_data_and_keeps_the_target_hidden()
    {
        var d = await SeedAsync();
        var client = d.T.As(Guid.CreateVersion7(), TestRoles.SecretAllow);

        Assert.True((await client.Ids(Product.EntityId)).SetEquals([d.PSecret]));
        var row = await (await client.GetAsync(DataUrl(Product.EntityId, d.PSecret))).Json();
        Assert.Equal(JsonValueKind.Null, row.GetProperty("Category.Name").ValueKind); // the display follows the caller's view of the target
        await (await client.GetAsync(DataUrl(Category.EntityId, d.Secret))).Problem(HttpStatusCode.NotFound);
        // A client filter over the unreadable target sees NULL (client criteria use the caller's view).
        Assert.Empty(await client.Ids(Product.EntityId, $$$"""{"filter":{"field":"Category.Code","op":"eq","value":"{{{TestRoles.SecretCode}}}"}}"""));
        Assert.Empty(await client.Ids(Product.EntityId, """{"filter":{"field":"Category.Code","op":"isNotNull"}}"""));
    }
}
