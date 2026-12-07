using static Keel.Integration.Tests.Http;

namespace Keel.Integration.Tests;

/// <summary>
/// Audit trail and <c>GET /api/data/{entity}/{id}/history</c> end to end (design §5): rows are written in the commit transaction,
/// history never reveals unreadable members, objects, link targets or reference captions, sensitive members are masked, denied
/// history is a 403 without a layout panel, and an unreadable / foreign / missing object is the same 404 as <c>GET</c>.
/// </summary>
public sealed class AuditLeakTests(KeelStack stack)
{
    public static string HistoryUrl(string entity, Guid id, string query = "") => $"/api/data/{entity}/{id}/history{query}";

    private static async Task<List<JsonElement>> Entries(HttpClient client, string entity, Guid id) =>
        [.. (await (await client.GetAsync(HistoryUrl(entity, id))).Json()).GetProperty("entries").EnumerateArray()];

    private static List<string?> Members(JsonElement entry) =>
        [.. entry.GetProperty("changes").EnumerateArray().Select(c => c.TryGetProperty("member", out var m) ? m.GetString() : null)];

    private static JsonElement Change(JsonElement entry, string member) =>
        entry.GetProperty("changes").EnumerateArray().Single(c => c.TryGetProperty("member", out var m) && m.GetString() == member);

    private static async Task<string> ETag(HttpClient client, string entity, Guid id) =>
        (await client.GetAsync(DataUrl(entity, id))).Headers.ETag!.Tag;

    private static async Task Patch(HttpClient client, string entity, Guid id, string json, string? reason = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Patch, DataUrl(entity, id)) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };
        request.Headers.TryAddWithoutValidation("If-Match", await ETag(client, entity, id));
        if (reason is not null) request.Headers.Add("X-Keel-Reason", reason);
        await (await client.SendAsync(request)).Json();
    }

    [Fact]
    public async Task CreateUpdate_AreRecorded_NewestFirst_WithReasonAndUser()
    {
        var t = new Tenant(stack);
        var p = await t.ProductAsync("hist", t.ManagerId, price: 10m, cost: 4m);
        await Patch(t.Manager, Product.EntityId, p, """{"price":12.5}""", reason: "price review\tQ4");
        await Patch(t.Manager, Product.EntityId, p, """{"price":12.5}"""); // no change ⇒ no entry

        var entries = await Entries(t.Manager, Product.EntityId, p);
        Assert.Equal(["update", "create"], entries.Select(e => e.GetProperty("op").GetString()));
        var update = entries[0];
        Assert.Equal(["Price"], Members(update));
        Assert.Equal((10m, 12.5m), (Change(update, "Price").GetProperty("old").GetDecimal(), Change(update, "Price").GetProperty("new").GetDecimal()));
        Assert.Equal("price reviewQ4", update.GetProperty("reason").GetString()); // control characters stripped
        Assert.Equal(t.ManagerId, update.GetProperty("user").GetProperty("id").GetGuid());
        Assert.DoesNotContain("UpdatedAt", Members(entries[1])); // [Member(Audit = false)]
        Assert.Contains("Cost", Members(entries[1]));
    }

    [Fact]
    public async Task UnreadableMembers_AreRemoved_AndEntriesWithNothingLeft_AreDropped()
    {
        var t = new Tenant(stack);
        var userId = Guid.CreateVersion7();
        var p = await t.ProductAsync("mine", userId, price: 10000m, cost: 4444.25m);
        await Patch(t.Manager, Product.EntityId, p, """{"cost":7777.75}""");  // only Cost: invisible to OwnProducts
        await Patch(t.Manager, Product.EntityId, p, """{"price":11000,"cost":8888.5}""");
        var own = t.As(userId, TestRoles.OwnProducts);

        var response = await own.GetAsync(HistoryUrl(Product.EntityId, p));
        var text = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("Cost", text);
        // Four digits before the point: such a value can never occur inside a timestamp ("…:28.593289Z") or a GUID.
        foreach (var secret in new[] { "4444.25", "7777.75", "8888.5" }) Assert.DoesNotContain(secret, text);
        var entries = await Entries(own, Product.EntityId, p);
        Assert.Equal(["update", "create"], entries.Select(e => e.GetProperty("op").GetString()));
        Assert.Equal(["Price"], Members(entries[0]));
        // The manager sees all three entries.
        Assert.Equal(3, (await Entries(t.Manager, Product.EntityId, p)).Count);
    }

    [Fact]
    public async Task UnreadableForeignAndMissingObjects_AreTheSame404AsGet()
    {
        var t = new Tenant(stack);
        var theirs = await t.ProductAsync("theirs", Guid.CreateVersion7());
        var own = t.As(Guid.CreateVersion7(), TestRoles.OwnProducts);
        var b = new Tenant(stack);
        var foreign = await b.ProductAsync("foreign", b.ManagerId);

        var get = await (await own.GetAsync(DataUrl(Product.EntityId, theirs))).Problem(HttpStatusCode.NotFound);
        Assert.Equal(get, await (await own.GetAsync(HistoryUrl(Product.EntityId, theirs))).Problem(HttpStatusCode.NotFound));
        Assert.Equal(get, await (await own.GetAsync(HistoryUrl(Product.EntityId, Guid.CreateVersion7()))).Problem(HttpStatusCode.NotFound));
        Assert.Equal(get, await (await t.Manager.GetAsync(HistoryUrl(Product.EntityId, foreign))).Problem(HttpStatusCode.NotFound));
        // A deleted object's history is gone with it (the 404 of GET, no existence oracle).
        using var delete = new HttpRequestMessage(HttpMethod.Delete, DataUrl(Product.EntityId, theirs));
        delete.Headers.TryAddWithoutValidation("If-Match", await ETag(t.Manager, Product.EntityId, theirs));
        Assert.Equal(HttpStatusCode.NoContent, (await t.Manager.SendAsync(delete)).StatusCode);
        Assert.Equal(get, await (await t.Manager.GetAsync(HistoryUrl(Product.EntityId, theirs))).Problem(HttpStatusCode.NotFound));
    }

    [Fact]
    public async Task DeniedHistory_Is403_NotAuditedEntity_Is404_AndCursorIsValidated()
    {
        var order = (await stack.Victor.AllRows(PurchaseOrder.EntityId)).First().GetProperty("Id").GetGuid();
        Assert.Equal($"Viewing the history of 'Purchase Order' is not allowed.",
            await (await stack.Victor.GetAsync(HistoryUrl(PurchaseOrder.EntityId, order))).Problem(HttpStatusCode.Forbidden));
        await (await stack.Admin.GetAsync(HistoryUrl(PurchaseOrder.EntityId, order))).Json();
        var category = (await stack.Admin.AllRows(Category.EntityId)).First().GetProperty("Id").GetGuid();
        Assert.Equal("Unknown entity.", await (await stack.Admin.GetAsync(HistoryUrl(Category.EntityId, category))).Problem(HttpStatusCode.NotFound));
        var product = (await stack.Victor.AllRows(Product.EntityId)).First().GetProperty("Id").GetGuid();
        await (await stack.Victor.GetAsync(HistoryUrl(Product.EntityId, product))).Json(); // history for readers
        await (await stack.Admin.GetAsync(HistoryUrl(Product.EntityId, product, "?before=nope"))).Problem(HttpStatusCode.BadRequest);
        await (await stack.Admin.GetAsync(HistoryUrl(Product.EntityId, product, "?take=0"))).Problem(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task SensitiveMember_IsMaskedForReaders_AndRemovedForDeniedReaders()
    {
        var t = new Tenant(stack);
        var repId = Guid.CreateVersion7();
        var p = await t.ProductAsync("notes", repId);
        await Patch(t.Manager, Product.EntityId, p, """{"supplierNotes":"call Bob, 3% rebate"}""");

        var raw = await (await t.Manager.GetAsync(HistoryUrl(Product.EntityId, p))).Content.ReadAsStringAsync();
        Assert.DoesNotContain("rebate", raw);
        var change = Change((await Entries(t.Manager, Product.EntityId, p))[0], "SupplierNotes");
        Assert.True(change.GetProperty("masked").GetBoolean());
        Assert.False(change.TryGetProperty("old", out _) || change.TryGetProperty("new", out _));

        var rep = t.As(repId, SampleRoles.SalesRep); // DenyMembers(Read, SupplierNotes)
        var repText = await (await rep.GetAsync(HistoryUrl(Product.EntityId, p))).Content.ReadAsStringAsync();
        Assert.DoesNotContain("SupplierNotes", repText);
        Assert.Equal(["create"], (await Entries(rep, Product.EntityId, p)).Select(e => e.GetProperty("op").GetString()));
        // The audit row itself never stored the value.
        var stored = await stack.AdminScalarAsync($"SELECT string_agg(changes, '|') FROM keel.audit_log WHERE object_id = '{p}'");
        Assert.DoesNotContain("rebate", stored);
    }

    [Fact]
    public async Task Links_ShowOnlyReadableTargets_AndReferenceCaptionsOnlyForReadableObjects()
    {
        var t = new Tenant(stack);
        var publicCat = await t.CategoryAsync("Tools", TestRoles.PublicCategoryCode);
        var secretCat = await t.CategoryAsync("Secret project", "SEC");
        var p = await t.ProductAsync("linked", t.ManagerId, category: secretCat);
        await Patch(t.Manager, Product.EntityId, p, $$"""{"categoryId":"{{publicCat}}"}""");
        var green = (await (await t.Manager.PostJson(DataUrl(Tag.EntityId), """{"name":"Eco","color":"green"}""")).Json(HttpStatusCode.Created)).GetProperty("Id").GetGuid();
        var red = (await (await t.Manager.PostJson(DataUrl(Tag.EntityId), """{"name":"Hot","color":"red"}""")).Json(HttpStatusCode.Created)).GetProperty("Id").GetGuid();
        await (await t.Manager.PostJson($"/api/data/{Product.EntityId}/{p}/collections/Tags/link", $$"""{"ids":["{{green}}","{{red}}"]}""")).Json();

        var catalog = await (await t.As(Guid.CreateVersion7(), TestRoles.PublicCatalog).GetAsync(HistoryUrl(Product.EntityId, p))).Json();
        var refs = catalog.GetProperty("references").GetProperty(Category.EntityId);
        Assert.Equal("Tools", refs.GetProperty(publicCat.ToString()).GetString());
        Assert.False(refs.TryGetProperty(secretCat.ToString(), out _));
        Assert.DoesNotContain("Secret project", catalog.GetRawText());

        var greenUser = await (await t.As(Guid.CreateVersion7(), TestRoles.GreenTags).GetAsync(HistoryUrl(Product.EntityId, p))).Json();
        var link = greenUser.GetProperty("entries").EnumerateArray().Single(e => e.GetProperty("op").GetString() == "link");
        var ids = link.GetProperty("changes")[0].GetProperty("ids").EnumerateArray().Select(i => i.GetGuid()).ToList();
        Assert.Equal([green], ids);
        Assert.DoesNotContain(red.ToString(), greenUser.GetRawText());
        Assert.DoesNotContain("Hot", greenUser.GetRawText());
    }

    [Fact]
    public async Task FailedCommit_WritesNoAuditRow_AndAppRoleCannotRewriteTheTrail()
    {
        var t = new Tenant(stack);
        var a = await t.ProductAsync("dup-a", t.ManagerId);
        await t.ProductAsync("dup-b", t.ManagerId);
        using (var request = new HttpRequestMessage(HttpMethod.Patch, DataUrl(Product.EntityId, a))
               { Content = new StringContent("""{"sku":"dup-b-sku","price":13}""", System.Text.Encoding.UTF8, "application/json") })
        {
            request.Headers.TryAddWithoutValidation("If-Match", await ETag(t.Manager, Product.EntityId, a));
            Assert.Equal(HttpStatusCode.BadRequest, (await t.Manager.SendAsync(request)).StatusCode); // [Unique]: nothing committed
        }
        Assert.Single(await Entries(t.Manager, Product.EntityId, a));
        Assert.Equal("2", await stack.AdminScalarAsync($"SELECT count(*) FROM keel.audit_log WHERE tenant_id = '{t.Id}'"));

        await using var app = new NpgsqlConnection(stack.AppConnectionString);
        await app.OpenAsync();
        await using (var set = new NpgsqlCommand($"SELECT set_config('app.tenant_id', '{t.Id}', false)", app)) await set.ExecuteNonQueryAsync();
        foreach (var sql in new[] { "UPDATE keel.audit_log SET changes = '[]'", "DELETE FROM keel.audit_log", "TRUNCATE keel.audit_log",
                     "SELECT count(*) FROM keel.outbox", "DELETE FROM keel.audit_head", "SELECT count(*) FROM keel.audit_log_default" })
        {
            await using var command = new NpgsqlCommand(sql, app);
            var ex = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
            Assert.Equal("42501", ex.SqlState);
        }
    }
}
