using System.Net.Http.Headers;
using System.Text;
using static Keel.Integration.Tests.Http;

namespace Keel.Integration.Tests;

/// <summary>
/// Import (design §12): an import never does more than the caller's POST / PATCH bodies could, never reveals more than its
/// <c>/query</c> could, previews without side effects, and commits exactly what was previewed (or refuses).
/// </summary>
public sealed class ImportLeakTests(KeelStack stack)
{
    private static readonly string P = Product.EntityId;

    private static Task<HttpResponseMessage> Upload(HttpClient client, string csv, string entity = "")
    {
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes(csv.Replace("\n", "\r\n")));
        content.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/data/{(entity.Length > 0 ? entity : P)}/import") { Content = content };
        request.Headers.Add("X-File-Name", "import.csv");
        return client.SendAsync(request);
    }

    private static async Task<Guid> UploadOk(HttpClient client, string csv) =>
        (await (await Upload(client, csv)).Json(HttpStatusCode.Created)).GetProperty("importId").GetGuid();

    private static string Mapping(params (int Index, string Member, string? Match)[] columns) =>
        "{\"columns\":[" + string.Join(',', columns.Select(c => $"{{\"index\":{c.Index},\"member\":\"{c.Member}\"" + (c.Match is null ? "" : $",\"match\":\"{c.Match}\"") + "}"))
        + "],\"options\":{\"numberFormat\":\"dot\",\"dateFormat\":\"ymd\"}}";

    private static async Task<JsonElement> Run(HttpClient client, string url, string json)
    {
        var response = await client.PostJson(url, json);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);
        var last = text.Split("\n\n", StringSplitOptions.RemoveEmptyEntries)[^1].Split('\n');
        Assert.True(last[0] == "event: result", text);
        return JsonDocument.Parse(last[1]["data: ".Length..]).RootElement.Clone();
    }

    private static Task<JsonElement> Preview(HttpClient client, Guid id, string mapping) => Run(client, $"/api/imports/{id}/preview", mapping);

    private static async Task<List<JsonElement>> Rows(HttpClient client, Guid id) =>
        [.. (await (await client.GetAsync($"/api/imports/{id}/rows?take=500")).Json()).GetProperty("rows").EnumerateArray()];

    private static string Errors(JsonElement row) => row.TryGetProperty("errors", out var e) ? e.GetRawText() : "";

    [Fact]
    public async Task MemberWriteDeny_IsNeverImported_AndForcedMappingFailsLikeTheBody()
    {
        var t = new Tenant(stack);
        var clerk = t.As(Guid.CreateVersion7(), TestRoles.Clerk);
        var inspection = await (await Upload(clerk, "SKU,Name,Price\nC-1,Clip,5\n")).Json(HttpStatusCode.Created);
        var id = inspection.GetProperty("importId").GetGuid();
        Assert.DoesNotContain(inspection.GetProperty("members").EnumerateArray(), m => m.GetProperty("name").GetString() == "Price");
        Assert.False(inspection.GetProperty("columns")[2].TryGetProperty("suggested", out _));

        var forced = await clerk.PostJson($"/api/imports/{id}/preview", Mapping((0, "Sku", null), (1, "Name", null), (2, "Price", null)));
        var body = await (await clerk.PostJson(DataUrl(P), """{"name":"x","sku":"x","price":5}""")).Content.ReadAsStringAsync();
        var forcedBody = await forced.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Forbidden, forced.StatusCode);
        Assert.Contains("keel.forbidden.member", forcedBody);
        Assert.Contains("keel.forbidden.member", body);

        var template = await (await clerk.GetAsync($"/api/data/{P}/import/template?format=csv")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("Price", template);
        Assert.Contains("Sku", template);
    }

    [Fact]
    public async Task ReferenceByDisplay_UnreadableAndMissingAreIdentical_AndAmbiguityCountsReadableRowsOnly()
    {
        var t = new Tenant(stack);
        await t.CategoryAsync("Dahili", TestRoles.SecretCode);
        await t.CategoryAsync("Ofis", TestRoles.PublicCategoryCode);
        await t.CategoryAsync("Ofis", "XYZ");
        var clerk = t.As(Guid.CreateVersion7(), TestRoles.CatalogClerk);
        const string csv = "SKU,Name,Price,Cost,Category\nR-1,One,5,1,Dahili\nR-2,Two,5,1,Nonexistent\nR-3,Three,5,1,ofis\n";
        var mapping = Mapping((0, "Sku", null), (1, "Name", null), (2, "Price", null), (3, "Cost", null), (4, "CategoryId", "display"));

        var id = await UploadOk(clerk, csv);
        var summary = (await Preview(clerk, id, mapping)).GetProperty("summary");
        Assert.Equal(2, summary.GetProperty("error").GetInt32());
        var rows = await Rows(clerk, id);
        var hidden = rows[0].GetProperty("errors").GetProperty("4")[0].GetString()!;
        var missing = rows[1].GetProperty("errors").GetProperty("4")[0].GetString()!;
        Assert.Equal(hidden.Replace("Dahili", "X", StringComparison.Ordinal), missing.Replace("Nonexistent", "X", StringComparison.Ordinal));
        Assert.Equal("new", rows[2].GetProperty("status").GetString()); // only one readable "Ofis": no ambiguity, folded case matches

        var managerId = await UploadOk(t.Manager, csv);
        await Preview(t.Manager, managerId, mapping);
        var managerRows = await Rows(t.Manager, managerId);
        Assert.Equal("new", managerRows[0].GetProperty("status").GetString());
        Assert.Contains("several", Errors(managerRows[2]), StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnreadableExistingObject_IsNeverUpdated_AndIdMatchHasNoOracle()
    {
        var t = new Tenant(stack);
        var repId = Guid.CreateVersion7();
        var rep = t.As(repId, SampleRoles.SalesRep);
        var foreign = await t.ProductAsync("Foreign", Guid.CreateVersion7(), price: 77m);
        var id = await UploadOk(rep, "SKU,Name,Price\nForeign-sku,Mine,5\n");
        var result = await Preview(rep, id, Mapping((0, "Sku", null), (1, "Name", null), (2, "Price", null)));
        Assert.Equal(0, result.GetProperty("summary").GetProperty("update").GetInt32());
        var row = (await Rows(rep, id))[0];
        Assert.Equal("error", row.GetProperty("status").GetString());
        var post = await (await rep.PostJson(DataUrl(P), """{"name":"Mine","sku":"Foreign-sku","price":5}""")).Content.ReadAsStringAsync();
        Assert.Contains("Another product already uses this SKU.", post);
        Assert.Contains("Another product already uses this SKU.", Errors(row));
        Assert.DoesNotContain("77", Errors(row));

        var byId = await UploadOk(rep, $"Id,Name\n{foreign},A\n{Guid.CreateVersion7()},B\n");
        await Preview(rep, byId, Mapping((0, "Id", null), (1, "Name", null)));
        var idRows = await Rows(rep, byId);
        Assert.Equal(Errors(idRows[0]), Errors(idRows[1]));
        Assert.Equal("Foreign", (await t.GetAsync(P, foreign)).GetProperty("Name").GetString());
    }

    [Fact]
    public async Task Preview_HasNoSideEffects()
    {
        var t = new Tenant(stack);
        await t.ProductAsync("Existing", t.ManagerId);
        string Count(string table) => $"SELECT count(*) FROM keel.{table} WHERE tenant_id = '{t.Id}'";
        var before = (await stack.AdminScalarAsync(Count("audit_log")), await stack.AdminScalarAsync(Count("outbox")));
        var csv = new StringBuilder("SKU,Name,Price,Cost\nExisting-sku,Renamed,10,4\n");
        for (var i = 0; i < 60; i++) csv.Append("N-").Append(i).Append(",Name ").Append(i).Append(",5,1\n");
        var id = await UploadOk(t.Manager, csv.ToString());
        var result = await Preview(t.Manager, id, Mapping((0, "Sku", null), (1, "Name", null), (2, "Price", null), (3, "Cost", null)));
        Assert.Equal(60, result.GetProperty("summary").GetProperty("new").GetInt32());
        Assert.Equal(1, result.GetProperty("summary").GetProperty("update").GetInt32());
        Assert.Equal(before, (await stack.AdminScalarAsync(Count("audit_log")), await stack.AdminScalarAsync(Count("outbox"))));
        Assert.Single(await t.Manager.AllRows(P));
        // No transaction stays open after the preview. Other tests run in parallel and may sit briefly between two statements of
        // their own transaction, so wait for the server-wide count to drop to 0 instead of sampling it once.
        var idle = "";
        for (var i = 0; i < 50 && idle != "0"; i++)
        {
            if (i > 0) await Task.Delay(100);
            idle = await stack.AdminScalarAsync("SELECT count(*) FROM pg_stat_activity WHERE state = 'idle in transaction' AND usename = 'keel_app'");
        }
        Assert.Equal("0", idle);
    }

    [Fact]
    public async Task Commit_EqualsPreview_OrRefuses()
    {
        var t = new Tenant(stack);
        var target = await t.ProductAsync("Target", t.ManagerId);
        var mapping = Mapping((0, "Sku", null), (1, "Name", null));
        const string csv = "SKU,Name\nTarget-sku,Changed\nNew-1,Fresh\n";

        // A PATCH between preview and commit: that row fails, the rest is imported; a second commit is refused.
        var id = await UploadOk(t.Manager, csv);
        var hash = (await Preview(t.Manager, id, mapping)).GetProperty("hash").GetString();
        await (await t.Manager.PatchJson(DataUrl(P, target), """{"stock":3}""")).Json();
        var commit = await Run(t.Manager, $"/api/imports/{id}/commit", $$"""{"mode":"validOnly","hash":"{{hash}}"}""");
        Assert.Equal(1, commit.GetProperty("created").GetInt32());
        Assert.Equal(1, commit.GetProperty("failed").GetInt32());
        Assert.Contains("changed after the preview", Errors((await Rows(t.Manager, id))[0]));
        Assert.Equal("Target", (await t.GetAsync(P, target)).GetProperty("Name").GetString());
        await (await t.Manager.PostJson($"/api/imports/{id}/commit", $$"""{"mode":"validOnly","hash":"{{hash}}"}""")).Problem(HttpStatusCode.Conflict);
        Assert.Equal("1", await stack.AdminScalarAsync($"SELECT count(*) FROM keel.audit_log WHERE tenant_id = '{t.Id}' AND entity_id = 'Keel.Import'"));

        // allOrNothing with a row that fails at commit rolls everything back.
        var id2 = await UploadOk(t.Manager, "SKU,Name\nTarget-sku,Again\nNew-2,Fresh\n");
        var hash2 = (await Preview(t.Manager, id2, mapping)).GetProperty("hash").GetString();
        await (await t.Manager.PatchJson(DataUrl(P, target), """{"stock":4}""")).Json();
        var rolled = await Run(t.Manager, $"/api/imports/{id2}/commit", $$"""{"mode":"allOrNothing","hash":"{{hash2}}"}""");
        Assert.Equal("rolledBack", rolled.GetProperty("status").GetString());
        Assert.Equal(2, (await t.Manager.AllRows(P)).Count); // Target + New-1 only

        // A preview with another mapping makes the earlier hash stale.
        var id3 = await UploadOk(t.Manager, csv);
        var first = (await Preview(t.Manager, id3, mapping)).GetProperty("hash").GetString();
        await Preview(t.Manager, id3, Mapping((0, "Sku", null), (1, "Name", null)).Replace("\"dot\"", "\"comma\""));
        var stale = await t.Manager.PostJson($"/api/imports/{id3}/commit", $$"""{"mode":"validOnly","hash":"{{first}}"}""");
        Assert.Contains("import.previewStale", await stale.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task DenyImport_ViewAs_And_Tenants()
    {
        var t = new Tenant(stack);
        var noImport = t.As(Guid.CreateVersion7(), TestRoles.NoImport);
        Assert.Contains("keel.forbidden.import", await (await Upload(noImport, "SKU\nX\n")).Content.ReadAsStringAsync());
        var meta = await (await noImport.GetAsync("/api/meta")).Json();
        var product = meta.GetProperty("entities").EnumerateArray().Single(e => e.GetProperty("id").GetString() == P);
        Assert.False(product.GetProperty("operations").GetProperty("import").GetBoolean());
        var managerMeta = await (await t.Manager.GetAsync("/api/meta")).Json();
        Assert.True(managerMeta.GetProperty("entities").EnumerateArray().Single(e => e.GetProperty("id").GetString() == P)
            .GetProperty("operations").GetProperty("import").GetBoolean());

        var id = await UploadOk(t.Manager, "SKU,Name\nT-1,x\n");
        var other = new Tenant(stack).Manager;
        var bodies = new List<string>();
        foreach (var (client, target) in new[] { (other, id), (t.As(Guid.CreateVersion7(), SampleRoles.Manager), id), (t.Manager, Guid.CreateVersion7()) })
        {
            using var doc = JsonDocument.Parse(await (await client.PostJson($"/api/imports/{target}/preview", "{\"columns\":[]}")).Content.ReadAsStringAsync());
            bodies.Add(doc.RootElement.GetProperty("status").GetInt32() + doc.RootElement.GetProperty("detail").GetString());
        }
        Assert.Single(bodies.Distinct());
        Assert.Equal("0", await stack.AdminScalarAsync($"SELECT count(*) FROM keel.import WHERE id = '{id}' AND tenant_id <> '{t.Id}'"));
    }
}
