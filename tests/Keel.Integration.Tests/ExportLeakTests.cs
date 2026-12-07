using System.IO.Compression;
using System.Text;
using static Keel.Integration.Tests.Http;

namespace Keel.Integration.Tests;

/// <summary>
/// <c>POST /api/data/{entity}/export</c> end to end (design §5): an export contains exactly the rows and columns the caller could
/// query — never unreadable or sensitive members, unreadable rows or other tenants' rows — and fails before the first byte with the
/// same errors as <c>/query</c>; cells that a spreadsheet would evaluate are neutralised; the row limit is enforced.
/// </summary>
public sealed class ExportLeakTests(KeelStack stack)
{
    private static string ExportUrl(string entity, string format = "csv", string extra = "") => $"/api/data/{entity}/export?format={format}{extra}";

    private static async Task<string> Csv(HttpResponseMessage response)
    {
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, Encoding.UTF8.GetString(bytes));
        Assert.Equal("text/csv", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]); // UTF-8 BOM: Excel opens it as UTF-8
        return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
    }

    private static List<string> Lines(string csv) => [.. csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries)];

    [Fact]
    public async Task Sales_ExportsOnlyReadableColumns_AndUnreadableFieldsFailLikeQuery()
    {
        var t = new Tenant(stack);
        var aliceId = Guid.CreateVersion7();
        await t.ProductAsync("own-1", aliceId, price: 10m, cost: 4.125m);
        await t.ProductAsync("own-2", aliceId, price: 11m, cost: 4.125m);
        var rep = t.As(aliceId, SampleRoles.SalesRep); // own products only, Cost and SupplierNotes hidden
        await t.ProductAsync("other", Guid.CreateVersion7(), price: 99m);

        var csv = await Csv(await rep.PostJson(ExportUrl(Product.EntityId), "{}"));
        var lines = Lines(csv);
        Assert.DoesNotContain("Cost", lines[0]);
        Assert.DoesNotContain("Supplier", lines[0]);
        Assert.DoesNotContain("4.125", csv);
        Assert.DoesNotContain("other", csv);
        Assert.Equal(3, lines.Count); // header + own rows only
        Assert.Equal((await rep.AllRows(Product.EntityId)).Count, lines.Count - 1);

        var query = await (await rep.PostJson(QueryUrl(Product.EntityId), """{"select":["Name","Cost"]}""")).Problem(HttpStatusCode.BadRequest);
        Assert.Equal(query, await (await rep.PostJson(ExportUrl(Product.EntityId), """{"select":["Name","Cost"]}""")).Problem(HttpStatusCode.BadRequest));
        var filter = """{"filter":{"field":"Cost","op":"gt","value":1}}""";
        Assert.Equal(await (await rep.PostJson(QueryUrl(Product.EntityId), filter)).Problem(HttpStatusCode.BadRequest),
            await (await rep.PostJson(ExportUrl(Product.EntityId), filter)).Problem(HttpStatusCode.BadRequest));
        Assert.Equal(string.Format(UnknownField, "SupplierNotes"),
            await (await rep.PostJson(ExportUrl(Product.EntityId), """{"select":["SupplierNotes"]}""")).Problem(HttpStatusCode.BadRequest));
    }

    [Fact]
    public async Task SensitiveMembers_AreNeverExported_EvenToFullReaders()
    {
        var t = new Tenant(stack);
        var p = await t.ProductAsync("noted", t.ManagerId);
        var get = await t.GetAsync(Product.EntityId, p);
        using var patch = new HttpRequestMessage(HttpMethod.Patch, DataUrl(Product.EntityId, p))
            { Content = new StringContent("""{"supplierNotes":"secret-rebate"}""", Encoding.UTF8, "application/json") };
        patch.Headers.TryAddWithoutValidation("If-Match", (await t.Manager.GetAsync(DataUrl(Product.EntityId, p))).Headers.ETag!.Tag);
        await (await t.Manager.SendAsync(patch)).Json();
        Assert.True(get.ValueKind == JsonValueKind.Object);

        var csv = await Csv(await t.Manager.PostJson(ExportUrl(Product.EntityId), "{}"));
        Assert.DoesNotContain("secret-rebate", csv);
        Assert.Equal(string.Format(UnknownField, "SupplierNotes"),
            await (await t.Manager.PostJson(ExportUrl(Product.EntityId), """{"select":["Name","SupplierNotes"]}""")).Problem(HttpStatusCode.BadRequest));
    }

    [Fact]
    public async Task CrossTenant_DeniedCapability_AndInvalidRequests_FailBeforeAnyByte()
    {
        var bob = await Csv(await stack.Bob.PostJson(ExportUrl(Product.EntityId), """{"select":["Id"],"filter":{"field":"Name","op":"startsWith","value":"Electronics"}}"""));
        var tenantA = await stack.Admin.Ids(Product.EntityId);
        Assert.All(Lines(bob).Skip(1), id => Assert.DoesNotContain(Guid.Parse(id), tenantA));

        Assert.Equal("Exporting 'Product' is not allowed.",
            await (await stack.Victor.PostJson(ExportUrl(Product.EntityId), "{}")).Problem(HttpStatusCode.Forbidden));
        await (await stack.Admin.PostJson(ExportUrl(Product.EntityId, "pdf"), "{}")).Problem(HttpStatusCode.BadRequest);
        await (await stack.Admin.PostJson(ExportUrl(Product.EntityId, "csv", "&tz=Mars/Base"), "{}")).Problem(HttpStatusCode.BadRequest);
        Assert.Equal("Export takes filter, sort and select only.",
            await (await stack.Admin.PostJson(ExportUrl(Product.EntityId), """{"groupBy":"Status"}""")).Problem(HttpStatusCode.BadRequest));
        await (await stack.Tina.PostJson(ExportUrl(SensorReading.EntityId), "{}")).Problem(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task RowLimit_IsEnforcedUpFront_WithAStableCode()
    {
        var response = await stack.Admin.PostJson(ExportUrl(Product.EntityId), "{}"); // 40 seeded products > 25
        Assert.Equal($"The export is limited to {KeelStack.ExportMaxRows} rows; narrow the filter.", await response.Problem(HttpStatusCode.BadRequest));
        var body = await (await stack.Admin.PostJson(ExportUrl(Product.EntityId, "xlsx"), "{}")).Content.ReadAsStringAsync();
        Assert.Contains("\"code\":\"export.tooManyRows\"", body);
        var filtered = await Csv(await stack.Admin.PostJson(ExportUrl(Product.EntityId), """{"select":["Name"],"filter":{"field":"Name","op":"startsWith","value":"Electronics"}}"""));
        Assert.InRange(Lines(filtered).Count - 1, 1, KeelStack.ExportMaxRows);
    }

    [Fact]
    public async Task FormulaInjection_IsNeutralised_InCsvAndXlsx_AndNumbersAreInvariant()
    {
        var t = new Tenant(stack);
        await t.ProductAsync("=HYPERLINK(\\\"http://evil\\\",\\\"x\\\")", t.ManagerId, price: 1234.5m);
        await t.ProductAsync("@SUM(A1)", t.ManagerId, price: 2m, cost: 1m);
        await t.ProductAsync("plain, \\\"quoted\\\"", t.ManagerId, price: 3m, cost: 1m);

        // Semicolon files default to a decimal comma (spreadsheets of comma-decimal locales); decimal=point keeps invariant numbers.
        var comma = Lines(await Csv(await t.Manager.PostJson(ExportUrl(Product.EntityId, "csv", "&delimiter=semicolon"),
            """{"select":["Name","Price"],"sort":[{"field":"Price"}]}""")));
        Assert.EndsWith(";1234,5", comma[^1], StringComparison.Ordinal);
        var response = await t.Manager.PostJson(ExportUrl(Product.EntityId, "csv", "&delimiter=semicolon&decimal=point"),
            """{"select":["Name","Price"],"sort":[{"field":"Price"}]}""");
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        var lines = Lines(await Csv(response));
        Assert.Equal(["Name;Price", "'@SUM(A1);2", "\"plain, \"\"quoted\"\"\";3", "\"'=HYPERLINK(\"\"http://evil\"\",\"\"x\"\")\";1234.5"], lines);

        var xlsx = await t.Manager.PostJson(ExportUrl(Product.EntityId, "xlsx"), """{"select":["Name","Price"],"sort":[{"field":"Price"}]}""");
        Assert.Equal(HttpStatusCode.OK, xlsx.StatusCode);
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", xlsx.Content.Headers.ContentType?.MediaType);
        await using var zip = new ZipArchive(await xlsx.Content.ReadAsStreamAsync());
        using var reader = new StreamReader(zip.GetEntry("xl/worksheets/sheet1.xml")!.Open());
        var sheet = await reader.ReadToEndAsync();
        Assert.DoesNotContain("<f>", sheet);         // never a formula cell
        Assert.Contains("=HYPERLINK", sheet);         // the text itself, as an inline string
        Assert.Contains("<v>1234.5</v>", sheet);      // numbers stay numbers
    }
}
