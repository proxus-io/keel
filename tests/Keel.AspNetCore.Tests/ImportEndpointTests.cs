using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text;

namespace Keel.AspNetCore.Tests;

/// <summary>Import end to end on the sample host: upload ⇒ inspect ⇒ preview (event stream) ⇒ commit, rows, errors file, template, limits.</summary>
public sealed class ImportEndpointTests(ApiFixture api)
{
    private static readonly string P = Product.EntityId;

    internal static Task<HttpResponseMessage> Upload(HttpClient client, string entity, byte[] bytes, string name = "products.csv")
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/data/{entity}/import") { Content = content };
        request.Headers.Add("X-File-Name", Uri.EscapeDataString(name));
        return client.SendAsync(request);
    }

    internal static byte[] Csv(string text) => Encoding.UTF8.GetBytes(text.Replace("\n", "\r\n"));

    /// <summary>Posts and parses the event stream: (event, data) in order.</summary>
    internal static async Task<List<(string Event, JsonElement Data)>> Stream(HttpClient client, string url, string json)
    {
        var response = await client.PostJson(url, json);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        var events = new List<(string, JsonElement)>();
        foreach (var block in text.Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            var lines = block.Split('\n');
            events.Add((lines[0]["event: ".Length..], JsonDocument.Parse(lines[1]["data: ".Length..]).RootElement.Clone()));
        }
        return events;
    }

    internal static string Mapping(params (int Index, string? Member, string? Match)[] columns) =>
        "{\"columns\":[" + string.Join(',', columns.Select(c => $"{{\"index\":{c.Index},\"member\":{(c.Member is null ? "null" : $"\"{c.Member}\"")}"
            + (c.Match is null ? "" : $",\"match\":\"{c.Match}\"") + "}")) + "],\"options\":{\"numberFormat\":\"dot\",\"dateFormat\":\"ymd\"}}";

    private static readonly string StandardMapping = Mapping((0, "Sku", null), (1, "Name", null), (2, "Price", null), (3, "Cost", null), (4, "CategoryId", "display"));

    [Fact]
    public async Task Upload_Preview_Commit_RoundTrip_ThenUpdateAndUnchanged()
    {
        var t = new Tenant(api);
        await t.CategoryAsync("Office");
        var upload = await (await Upload(t.Manager, P, Csv("SKU,Name,Price,Cost,Category\nA-1,Pen,2.5,1,Office\nA-2,Desk,100,40,office\nA-3,Bad,abc,1,Office\n")))
            .Json(HttpStatusCode.Created);
        var id = upload.GetProperty("importId").GetGuid();
        Assert.Equal("csv", upload.GetProperty("format").GetString());
        Assert.Equal("comma", upload.GetProperty("delimiter").GetString());
        Assert.Equal(3, upload.GetProperty("rowCount").GetInt32());
        Assert.Equal("Sku", upload.GetProperty("matchMember").GetString());
        var columns = upload.GetProperty("columns").EnumerateArray().ToList();
        Assert.Equal("Sku", columns[0].GetProperty("suggested").GetString());
        Assert.Equal("CategoryId", columns[4].GetProperty("suggested").GetString());
        Assert.Equal("display", columns[4].GetProperty("suggestedMatch").GetString());
        var members = upload.GetProperty("members").EnumerateArray().Select(m => m.GetProperty("name").GetString()).ToList();
        Assert.DoesNotContain("UpdatedAt", members);
        Assert.DoesNotContain("PhotoId", members);
        Assert.DoesNotContain("Attributes", members);
        Assert.DoesNotContain("Margin", members);

        var preview = await Stream(t.Manager, $"/api/imports/{id}/preview", StandardMapping);
        Assert.Equal("start", preview[0].Event);
        Assert.Equal(3, preview[0].Data.GetProperty("total").GetInt32());
        Assert.Equal("progress", preview[1].Event);
        var result = preview[^1];
        Assert.Equal("result", result.Event);
        Assert.Equal("previewed", result.Data.GetProperty("status").GetString());
        Assert.Equal(2, result.Data.GetProperty("summary").GetProperty("new").GetInt32());
        Assert.Equal(1, result.Data.GetProperty("summary").GetProperty("error").GetInt32());
        var hash = result.Data.GetProperty("hash").GetString()!;
        // Preview wrote nothing.
        Assert.Equal(0, await CountAsync(t, "A-"));

        var rowsResponse = await t.Manager.GetAsync($"/api/imports/{id}/rows?status=error");
        var rows = await rowsResponse.Json();
        Assert.True(rows.GetProperty("total").GetInt32() == 1, rows.ToString());
        Assert.Equal(1, rows.GetProperty("total").GetInt32());
        var bad = rows.GetProperty("rows")[0];
        Assert.Equal(4, bad.GetProperty("row").GetInt32());
        Assert.Equal("abc", bad.GetProperty("cells")[2].GetString());
        Assert.Contains("abc", bad.GetProperty("errors").GetProperty("2")[0].GetString());

        // A different hash is stale; allOrNothing with errors is refused.
        await (await t.Manager.PostJson($"/api/imports/{id}/commit", $$"""{"mode":"validOnly","hash":"{{new string('0', 64)}}"}""")).Problem(HttpStatusCode.Conflict);
        await (await t.Manager.PostJson($"/api/imports/{id}/commit", $$"""{"mode":"allOrNothing","hash":"{{hash}}"}""")).Problem(HttpStatusCode.BadRequest);

        var commit = await Stream(t.Manager, $"/api/imports/{id}/commit", $$"""{"mode":"validOnly","hash":"{{hash}}","reason":"Initial load"}""");
        var done = commit[^1].Data;
        Assert.Equal("committed", done.GetProperty("status").GetString());
        Assert.Equal(2, done.GetProperty("created").GetInt32());
        Assert.Equal(0, done.GetProperty("failed").GetInt32());
        Assert.Equal(1, done.GetProperty("skipped").GetInt32());
        Assert.Equal(2, await CountAsync(t, "A-"));
        var job = await (await t.Manager.GetAsync($"/api/imports/{id}")).Json();
        Assert.Equal("committed", job.GetProperty("status").GetString());
        await (await t.Manager.PostJson($"/api/imports/{id}/commit", $$"""{"mode":"validOnly","hash":"{{hash}}"}""")).Problem(HttpStatusCode.Conflict);

        // Re-import: A-1 unchanged, A-2 updated by SKU, A-4 new.
        var second = await (await Upload(t.Manager, P, Csv("SKU;Name;Price;Cost\nA-1;Pen;2.5;1\nA-2;Desk;120;40\nA-4;Lamp;9;3\n"))).Json(HttpStatusCode.Created);
        Assert.Equal("semicolon", second.GetProperty("delimiter").GetString());
        var id2 = second.GetProperty("importId").GetGuid();
        var p2 = await Stream(t.Manager, $"/api/imports/{id2}/preview", Mapping((0, "Sku", null), (1, "Name", null), (2, "Price", null), (3, "Cost", null)));
        var summary = p2[^1].Data.GetProperty("summary");
        Assert.Equal(1, summary.GetProperty("unchanged").GetInt32());
        Assert.Equal(1, summary.GetProperty("update").GetInt32());
        Assert.Equal(1, summary.GetProperty("new").GetInt32());
        var c2 = await Stream(t.Manager, $"/api/imports/{id2}/commit", $$"""{"mode":"allOrNothing","hash":"{{p2[^1].Data.GetProperty("hash").GetString()}}"}""");
        Assert.Equal("committed", c2[^1].Data.GetProperty("status").GetString());
        Assert.Equal(3, await CountAsync(t, "A-"));
    }

    [Fact]
    public async Task Permissions_NotFoundParity_Mapping_Errors()
    {
        var t = new Tenant(api);
        var viewer = t.As(Guid.CreateVersion7(), SampleRoles.Viewer);
        var forbidden = await Upload(viewer, P, Csv("SKU\nX\n"));
        Assert.Contains("import", await forbidden.Problem(HttpStatusCode.Forbidden), StringComparison.OrdinalIgnoreCase);
        await (await viewer.GetAsync($"/api/data/{P}/import/template")).Problem(HttpStatusCode.Forbidden);

        var upload = await (await Upload(t.Manager, P, Csv("SKU,Name,Updated,Notes\n=HYPERLINK(\"http://x\"),N,,\n"))).Json(HttpStatusCode.Created);
        var id = upload.GetProperty("importId").GetGuid();
        // Another user of the tenant and another tenant: the same 404 as a random id.
        var other = t.As(Guid.CreateVersion7(), SampleRoles.Manager);
        var foreign = new Tenant(api).Manager;
        var bodies = new List<string>();
        foreach (var (client, target) in new[] { (other, id), (foreign, id), (t.Manager, Guid.CreateVersion7()) })
        {
            var r = await client.GetAsync($"/api/imports/{target}");
            Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
            using var doc = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
            bodies.Add(doc.RootElement.GetProperty("detail").GetString() + "|" + doc.RootElement.GetProperty("code").GetString());
        }
        Assert.Single(bodies.Distinct());

        // Mapping: the body reader's codes.
        var readOnly = await t.Manager.PostJson($"/api/imports/{id}/preview", Mapping((0, "Sku", null), (2, "UpdatedAt", null)));
        Assert.Equal(HttpStatusCode.Forbidden, readOnly.StatusCode);
        Assert.Contains("keel.forbidden.readOnly", await readOnly.Content.ReadAsStringAsync());
        await (await t.Manager.PostJson($"/api/imports/{id}/preview", Mapping((0, "Sku", null), (2, "tenant_id", null)))).Problem(HttpStatusCode.BadRequest);
        var bad = await t.Manager.PostJson($"/api/imports/{id}/preview", Mapping((0, "Sku", null), (9, "Name", null)));
        Assert.Contains("import.badMapping", await bad.Content.ReadAsStringAsync());

        // The formula-like SKU is stored literally (Name is mapped; price below cost fails nothing here), and guarded in the errors CSV.
        var preview = await Stream(t.Manager, $"/api/imports/{id}/preview", Mapping((0, "Name", null), (1, "Sku", null)));
        Assert.Equal("previewed", preview[^1].Data.GetProperty("status").GetString());
        var errorsFile = await t.Manager.GetAsync($"/api/imports/{id}/errors?format=csv");
        Assert.Equal(HttpStatusCode.OK, errorsFile.StatusCode);
        var csv = await errorsFile.Content.ReadAsStringAsync();
        Assert.StartsWith("﻿SKU,Name,Updated,Notes,Errors", csv);

        var xlsx = await t.Manager.GetAsync($"/api/imports/{id}/errors");
        Assert.Equal(HttpStatusCode.OK, xlsx.StatusCode);
        var errorsXlsx = await xlsx.Content.ReadAsByteArrayAsync();
        using (var zip = new ZipArchive(new MemoryStream(errorsXlsx)))
            Assert.DoesNotContain("<f>", new StreamReader(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open()).ReadToEnd());
        // The errors file is meant to be fixed and uploaded again: Keel reads its own XLSX (main part declared by a Default content
        // type). This preview had no errors, so the workbook parses and has no data rows.
        var again = await Upload(t.Manager, P, errorsXlsx, "products-errors.xlsx");
        Assert.Contains("import.empty", await again.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.NoContent, (await t.Manager.DeleteAsync($"/api/imports/{id}")).StatusCode);
        await (await t.Manager.GetAsync($"/api/imports/{id}")).Problem(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Template_Formats_And_Limits()
    {
        var t = new Tenant(api);
        var template = await t.Manager.GetAsync($"/api/data/{P}/import/template?format=csv");
        Assert.Equal(HttpStatusCode.OK, template.StatusCode);
        var header = (await template.Content.ReadAsStringAsync()).TrimStart('﻿').Split("\r\n")[0].Split(',');
        Assert.Equal("Sku", header[0]);
        Assert.Contains("Price", header);
        Assert.DoesNotContain("Updated At", header);
        // A SalesRep cannot read Cost but may create it? Cost is not denied for create: the template follows create / write access.
        var rep = await (await t.As(Guid.CreateVersion7(), SampleRoles.SalesRep).GetAsync($"/api/data/{P}/import/template?format=csv")).Content.ReadAsStringAsync();
        Assert.StartsWith("﻿Sku", rep);

        var xlsx = await t.Manager.GetAsync($"/api/data/{P}/import/template");
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", xlsx.Content.Headers.ContentType?.MediaType);
        // An empty template has no data rows: uploading it as is reads the workbook and reports import.empty.
        var emptyTemplate = await Upload(t.Manager, P, await xlsx.Content.ReadAsByteArrayAsync(), "Product-template.xlsx");
        Assert.Contains("import.empty", await emptyTemplate.Content.ReadAsStringAsync());

        var pdf = await Upload(t.Manager, P, Encoding.ASCII.GetBytes("%PDF-1.7 hello"), "x.pdf");
        Assert.Contains("import.unsupportedFormat", await pdf.Content.ReadAsStringAsync());
        var empty = await Upload(t.Manager, P, Csv("SKU,Name\n"));
        Assert.Contains("import.empty", await empty.Content.ReadAsStringAsync());
        var unterminated = await Upload(t.Manager, P, Csv("SKU,Name\nA,\"open\n"));
        Assert.Contains("import.malformed", await unterminated.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task RowFailingInTheSession_LeavesNoTraceForLaterRows()
    {
        var t = new Tenant(api);
        // Row 3 fails in Validate (price below cost) after being created and applied in the session; rows 2 and 4 are imported.
        var id = (await (await Upload(t.Manager, P, Csv("SKU,Name,Price,Cost\nV-1,Ok,5,1\nV-2,Cheap,1,5\nV-3,Ok,5,1\n"))).Json(HttpStatusCode.Created))
            .GetProperty("importId").GetGuid();
        var mapping = Mapping((0, "Sku", null), (1, "Name", null), (2, "Price", null), (3, "Cost", null));
        var preview = await Stream(t.Manager, $"/api/imports/{id}/preview", mapping);
        Assert.Equal(1, preview[^1].Data.GetProperty("summary").GetProperty("error").GetInt32());
        var rows = await (await t.Manager.GetAsync($"/api/imports/{id}/rows?status=error")).Json();
        Assert.Contains("price must not be below the cost", rows.GetProperty("rows")[0].GetProperty("errors").GetProperty("2")[0].GetString());
        var commit = await Stream(t.Manager, $"/api/imports/{id}/commit", $$"""{"mode":"validOnly","hash":"{{preview[^1].Data.GetProperty("hash").GetString()}}"}""");
        Assert.Equal(2, commit[^1].Data.GetProperty("created").GetInt32());
        Assert.Equal(2, await CountAsync(t, "V-"));
    }

    private async Task<int> CountAsync(Tenant t, string skuPrefix)
    {
        var json = await (await t.Manager.PostJson($"/api/data/{P}/query",
            $$"""{"filter":{"field":"Sku","op":"startsWith","value":"{{skuPrefix}}"},"take":100}""")).Json();
        return json.GetProperty("rows").GetArrayLength();
    }
}
