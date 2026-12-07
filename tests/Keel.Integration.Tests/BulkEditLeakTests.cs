using System.Text;
using static Keel.Integration.Tests.Http;

namespace Keel.Integration.Tests;

/// <summary>
/// Bulk edit / delete: a bulk request never does more than the caller's PATCH / DELETE of each row could, never tells apart an
/// unreadable, a foreign-tenant and a missing id, writes nothing unless it commits, and leaves no transaction open.
/// </summary>
public sealed class BulkEditLeakTests(KeelStack stack)
{
    private static readonly string P = Product.EntityId;
    private static readonly string BulkUrl = $"/api/data/{P}/bulk";

    private static string Ids(params Guid[] ids) => "[" + string.Join(',', ids.Select(i => $"\"{i}\"")) + "]";

    private static async Task<JsonElement> Bulk(HttpClient client, string json) => await (await client.PostJson(BulkUrl, json)).Json();

    private static JsonElement RowOf(JsonElement result, Guid id) =>
        result.GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("id").GetGuid() == id);

    private static string Texts(JsonElement row) =>
        string.Join('|', row.GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("text").GetString()));

    private static JsonElement ProductMeta(JsonElement meta) =>
        meta.GetProperty("entities").EnumerateArray().Single(e => e.GetProperty("id").GetString() == P);

    [Fact]
    public async Task MemberWriteDeny_Is403LikeThePatchBody_AndIsNotOffered()
    {
        var t = new Tenant(stack);
        var p = await t.ProductAsync("Clip", t.ManagerId, price: 5m, cost: 1m);
        var clerk = t.As(Guid.CreateVersion7(), TestRoles.Clerk);
        var bulk = await clerk.PostJson(BulkUrl, $$$"""{"ids":{{{Ids(p)}}},"set":{"price":9}}""");
        var patch = await clerk.PatchJson(DataUrl(P, p), """{"price":9}""");
        Assert.Equal(HttpStatusCode.Forbidden, bulk.StatusCode);
        Assert.Equal(await patch.Problem(HttpStatusCode.Forbidden), await bulk.Problem(HttpStatusCode.Forbidden));
        Assert.Equal(5m, (await t.GetAsync(P, p)).GetProperty("Price").GetDecimal());

        var product = ProductMeta(await (await clerk.GetAsync("/api/meta")).Json());
        Assert.True(product.GetProperty("operations").GetProperty("bulkEdit").GetBoolean());
        var members = product.GetProperty("members").EnumerateArray().ToDictionary(m => m.GetProperty("name").GetString()!);
        Assert.False(members["Price"].TryGetProperty("bulkEdit", out _));
        Assert.True(members["Name"].GetProperty("bulkEdit").GetBoolean());
        Assert.False(members["UpdatedAt"].TryGetProperty("bulkEdit", out _));
        Assert.False(members["PhotoId"].TryGetProperty("bulkEdit", out _));
    }

    [Fact]
    public async Task ObjectWriteDeny_IsForbidden_AndUnreadableForeignAndMissingIdsAreIdentical()
    {
        var t = new Tenant(stack);
        var salesId = Guid.CreateVersion7();
        var own = await t.ProductAsync("Own", salesId);
        var foreign = await t.ProductAsync("Foreign", t.ManagerId);
        var other = new Tenant(stack);
        var otherTenant = await other.ProductAsync("Other", other.ManagerId);
        var missing = Guid.CreateVersion7();

        // Sales reads every product but writes its own only: the foreign row is readable, so "forbidden" reveals nothing new.
        var sales = t.As(salesId, SampleRoles.Sales);
        var result = await Bulk(sales, $$$"""{"ids":{{{Ids(own, foreign)}}},"set":{"name":"Renamed"},"mode":"validOnly"}""");
        Assert.Equal(1, result.GetProperty("updated").GetInt32());
        Assert.Equal("forbidden", RowOf(result, foreign).GetProperty("status").GetString());
        Assert.Equal("Foreign", (await t.GetAsync(P, foreign)).GetProperty("Name").GetString());
        Assert.Equal("Renamed", (await t.GetAsync(P, own)).GetProperty("Name").GetString());

        // SalesRep reads its own rows only: another owner's row, another tenant's row and a missing id give the same answer.
        var rep = t.As(salesId, SampleRoles.SalesRep);
        var hidden = await Bulk(rep, $$$"""{"ids":{{{Ids(own, foreign, otherTenant, missing)}}},"set":{"name":"Again"},"mode":"validOnly"}""");
        Assert.Equal(1, hidden.GetProperty("updated").GetInt32());
        Assert.Equal(3, hidden.GetProperty("notFound").GetInt32());
        var answers = new[] { foreign, otherTenant, missing }.Select(id => RowOf(hidden, id))
            .Select(r => r.GetProperty("status").GetString() + Texts(r) + r.GetRawText().Length).Distinct().ToList();
        Assert.Single(answers);
        Assert.Equal("Foreign", (await t.GetAsync(P, foreign)).GetProperty("Name").GetString());
        Assert.Equal("Other", (await other.GetAsync(P, otherTenant)).GetProperty("Name").GetString());

        // "All rows matching the filter" is re-evaluated under the caller's read criteria.
        var all = await Bulk(rep, """{"all":true,"set":{"stock":7}}""");
        Assert.Equal(1, all.GetProperty("total").GetInt32());
        Assert.Equal(0, (await t.GetAsync(P, foreign)).GetProperty("Stock").GetInt32());
        var unreadableFilter = await rep.PostJson(BulkUrl, """{"all":true,"filter":{"field":"Cost","op":"gt","value":0},"set":{"stock":1}}""");
        var query = await rep.PostJson(QueryUrl(P), """{"filter":{"field":"Cost","op":"gt","value":0}}""");
        Assert.Equal(await query.Problem(HttpStatusCode.BadRequest), await unreadableFilter.Problem(HttpStatusCode.BadRequest));
    }

    [Fact]
    public async Task DenyBulkEdit_ViewAs_AndTelemetry_AreRefused()
    {
        var t = new Tenant(stack);
        var p = await t.ProductAsync("Item", t.ManagerId);
        var noBulk = t.As(Guid.CreateVersion7(), TestRoles.NoBulkEdit);
        var denied = await noBulk.PostJson(BulkUrl, $$$"""{"ids":{{{Ids(p)}}},"set":{"name":"x"}}""");
        Assert.Contains("keel.forbidden.bulkEdit", await denied.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        var operations = ProductMeta(await (await noBulk.GetAsync("/api/meta")).Json()).GetProperty("operations");
        Assert.False(operations.GetProperty("bulkEdit").GetBoolean());
        Assert.False(operations.GetProperty("bulkDelete").GetBoolean());
        await (await noBulk.PatchJson(DataUrl(P, p), """{"name":"single"}""")).Json(); // single-object writes stay allowed

        var adminId = Guid.CreateVersion7();
        var admin = t.As(adminId, SampleRoles.Administrator);
        var token = (await (await admin.PostJson("/api/security/view-as", $$$"""{"roles":["{{{SampleRoles.Manager}}}"],"reason":"check"}""")).Json())
            .GetProperty("token").GetString()!;
        var viewAs = stack.Factory.CreateClient();
        viewAs.DefaultRequestHeaders.Authorization = admin.DefaultRequestHeaders.Authorization;
        viewAs.DefaultRequestHeaders.Add("X-Keel-View-As", token);
        var blocked = await viewAs.PostJson(BulkUrl, $$$"""{"ids":{{{Ids(p)}}},"set":{"name":"x"},"dryRun":true}""");
        Assert.Contains("keel.viewAs.readOnly", await blocked.Content.ReadAsStringAsync());
        Assert.Equal("single", (await t.GetAsync(P, p)).GetProperty("Name").GetString());

        var telemetry = await t.Manager.PostJson($"/api/data/{SensorReading.EntityId}/bulk", """{"all":true,"set":{"value":1}}""");
        await telemetry.Problem(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task AllOrNothing_RollsBackFully_ValidOnly_CommitsTheRest_WithTheReason()
    {
        var t = new Tenant(stack);
        var a = await t.ProductAsync("A", t.ManagerId, price: 10m, cost: 4m);
        var b = await t.ProductAsync("B", t.ManagerId, price: 10m, cost: 4m);
        var c = await t.ProductAsync("C", t.ManagerId, price: 10m, cost: 8m);
        string Count(string table, string extra = "") => $"SELECT count(*) FROM keel.{table} WHERE tenant_id = '{t.Id}'{extra}";
        var before = (await stack.AdminScalarAsync(Count("audit_log")), await stack.AdminScalarAsync(Count("outbox")));
        var body = $$$"""{"ids":{{{Ids(a, b, c)}}},"set":{"price":6},"reason":"Spring sale"}""";

        var rolled = await Bulk(t.Manager, body);
        Assert.Equal("rolledBack", rolled.GetProperty("status").GetString());
        Assert.Equal(2, rolled.GetProperty("updated").GetInt32());
        var failed = RowOf(rolled, c);
        Assert.Equal("failed", failed.GetProperty("status").GetString());
        Assert.Equal("Price", failed.GetProperty("messages")[0].GetProperty("member").GetString());
        foreach (var id in new[] { a, b, c }) Assert.Equal(10m, (await t.GetAsync(P, id)).GetProperty("Price").GetDecimal());
        Assert.Equal(before, (await stack.AdminScalarAsync(Count("audit_log")), await stack.AdminScalarAsync(Count("outbox"))));

        var preview = await Bulk(t.Manager, $$$"""{"ids":{{{Ids(a, b, c)}}},"set":{"price":6},"mode":"validOnly","dryRun":true}""");
        Assert.Equal("preview", preview.GetProperty("status").GetString());
        Assert.Equal(before, (await stack.AdminScalarAsync(Count("audit_log")), await stack.AdminScalarAsync(Count("outbox"))));

        var committed = await Bulk(t.Manager, $$$"""{"ids":{{{Ids(a, b, c)}}},"set":{"price":6},"reason":"Spring sale","mode":"validOnly"}""");
        Assert.Equal("committed", committed.GetProperty("status").GetString());
        Assert.Equal(2, committed.GetProperty("updated").GetInt32());
        Assert.Equal(6m, (await t.GetAsync(P, a)).GetProperty("Price").GetDecimal());
        Assert.Equal(10m, (await t.GetAsync(P, c)).GetProperty("Price").GetDecimal());
        var history = await (await t.Manager.GetAsync($"/api/data/{P}/{a}/history")).Json();
        Assert.Equal("Spring sale", history.GetProperty("entries")[0].GetProperty("reason").GetString());
        Assert.Equal("1", await stack.AdminScalarAsync(Count("audit_log", " AND entity_id = 'Keel.Bulk'")));

        // Nothing stays open after the requests (parallel tests may sit briefly between statements: wait for 0).
        var idle = "";
        for (var i = 0; i < 50 && idle != "0"; i++)
        {
            if (i > 0) await Task.Delay(100);
            idle = await stack.AdminScalarAsync("SELECT count(*) FROM pg_stat_activity WHERE state = 'idle in transaction' AND usename = 'keel_app'");
        }
        Assert.Equal("0", idle);
    }

    [Fact]
    public async Task StaleVersions_AreReported_AndBulkDeleteFollowsDeletePermission()
    {
        var t = new Tenant(stack);
        var a = await t.ProductAsync("A", t.ManagerId);
        var b = await t.ProductAsync("B", t.ManagerId);
        var version = (await t.GetAsync(P, a)).GetProperty("$version").GetString();
        await (await t.Manager.PatchJson(DataUrl(P, a), """{"stock":3}""")).Json();
        var stale = await Bulk(t.Manager, $$$"""{"items":[{"id":"{{{a}}}","version":"{{{version}}}"},{"id":"{{{b}}}"}],"set":{"stock":9},"mode":"validOnly"}""");
        Assert.Equal("stale", RowOf(stale, a).GetProperty("status").GetString());
        Assert.Equal(3, (await t.GetAsync(P, a)).GetProperty("Stock").GetInt32());
        Assert.Equal(9, (await t.GetAsync(P, b)).GetProperty("Stock").GetInt32());

        var sales = t.As(Guid.CreateVersion7(), SampleRoles.Sales);
        var refused = await sales.PostJson(BulkUrl, $$$"""{"ids":{{{Ids(a)}}},"delete":true}""");
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        var deleted = await Bulk(t.Manager, $$$"""{"ids":{{{Ids(a, b)}}},"delete":true}""");
        Assert.Equal(2, deleted.GetProperty("deleted").GetInt32());
        Assert.Empty(await t.Manager.AllRows(P));
    }

    [Fact]
    public async Task Limits_TooManyRows_AndIneligibleMembers()
    {
        var t = new Tenant(stack);
        var p = await t.ProductAsync("A", t.ManagerId);
        var many = new StringBuilder("{\"ids\":[");
        for (var i = 0; i < 1001; i++) many.Append(i == 0 ? "" : ",").Append('"').Append(Guid.CreateVersion7()).Append('"');
        many.Append("],\"set\":{\"stock\":1}}");
        Assert.Contains("bulk.tooManyRows", await (await t.Manager.PostJson(BulkUrl, many.ToString())).Content.ReadAsStringAsync());

        Assert.Contains("bulk.notEligible", await (await t.Manager.PostJson(BulkUrl, "{\"ids\":" + Ids(p) + ",\"set\":{\"attributes\":{\"a\":1}}}")).Content.ReadAsStringAsync());
        Assert.Contains("keel.forbidden.readOnly", await (await t.Manager.PostJson(BulkUrl, $$$"""{"ids":{{{Ids(p)}}},"set":{"updatedAt":null}}""")).Content.ReadAsStringAsync());
        var order = await t.Manager.PostJson($"/api/data/{PurchaseOrder.EntityId}/bulk", $$$"""{"ids":{{{Ids(p)}}},"set":{"status":"Ordered"}}""");
        var text = await order.Content.ReadAsStringAsync();
        Assert.True(text.Contains("keel.forbidden.stateMember", StringComparison.Ordinal) || text.Contains("keel.forbidden.member", StringComparison.Ordinal), text);
        Assert.Equal(HttpStatusCode.Forbidden, order.StatusCode);
    }
}
