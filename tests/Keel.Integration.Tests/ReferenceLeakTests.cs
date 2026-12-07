using static Keel.Integration.Tests.Http;

namespace Keel.Integration.Tests;

/// <summary>(4) Reference and lookup leaks: the display path of a reference ("Category.Name") follows the TARGET's read
/// permissions — type-level (no Category read at all) and object-level (only some categories readable).</summary>
public sealed class ReferenceLeakTests(KeelStack stack)
{
    private HttpClient Blind => stack.Client(DemoTenants.Alice, DemoTenants.TenantA, TestRoles.CategoryBlind);
    private HttpClient Catalog => stack.Client(DemoTenants.Alice, DemoTenants.TenantA, TestRoles.PublicCatalog);

    private static string? CategoryName(JsonElement row) =>
        row.TryGetProperty("Category.Name", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    [Fact]
    public async Task WithoutCategoryRead_ReferenceDisplayIsNeverReturned()
    {
        var admin = await stack.Admin.AllRows(Product.EntityId);
        Assert.Contains(admin, r => CategoryName(r) is not null);

        var rows = await Blind.AllRows(Product.EntityId);
        Assert.Equal(40, rows.Count);
        Assert.All(rows, r => Assert.Null(CategoryName(r)));            // no display path in the projection
        Assert.Contains(rows, r => r.GetProperty("CategoryId").ValueKind == JsonValueKind.String); // own FK column stays
        var get = await (await Blind.GetAsync(DataUrl(Product.EntityId, rows[0].GetProperty("Id").GetGuid()))).Json();
        Assert.Null(CategoryName(get));
    }

    [Theory]
    [InlineData("""{"select":["Name","#"]}""")]
    [InlineData("""{"filter":{"field":"#","op":"eq","value":"Tools"}}""")]
    [InlineData("""{"filter":{"field":"#","op":"isNull"}}""")]
    [InlineData("""{"sort":[{"field":"#"}]}""")]
    [InlineData("""{"groupBy":"#"}""")]
    [InlineData("""{"aggregates":[{"field":"#","fn":"min"}]}""")]
    public async Task WithoutCategoryRead_ReferencePath_LooksLikeAnUnknownField(string template)
    {
        foreach (var path in new[] { "Category.Name", "Category.Code", "Category.Id" })
        {
            var hidden = await (await Blind.PostJson(QueryUrl(Product.EntityId), template.Replace("#", path))).Problem(HttpStatusCode.BadRequest);
            var unknown = await (await Blind.PostJson(QueryUrl(Product.EntityId), template.Replace("#", "Category.Nope"))).Problem(HttpStatusCode.BadRequest);
            Assert.Equal(string.Format(UnknownField, path), hidden);
            Assert.Equal(string.Format(UnknownField, "Category.Nope"), unknown);
        }
    }

    [Fact]
    public async Task WithoutCategoryRead_CategoryEndpointsAre403()
    {
        var category = (await stack.Admin.Ids(Category.EntityId)).First();
        await (await Blind.GetAsync(LookupUrl(Category.EntityId))).Problem(HttpStatusCode.Forbidden);
        await (await Blind.GetAsync(LookupUrl(Category.EntityId, "Too"))).Problem(HttpStatusCode.Forbidden);
        await (await Blind.GetAsync(DataUrl(Category.EntityId, category))).Problem(HttpStatusCode.Forbidden);
        await (await Blind.PostJson(QueryUrl(Category.EntityId), "{}")).Problem(HttpStatusCode.Forbidden);
        await (await Blind.PostJson(QueryUrl(Category.EntityId), """{"groupBy":"Name"}""")).Problem(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task ObjectLevelCategoryRead_DisplayOnlyForReadableTargets()
    {
        var admin = (await stack.Admin.AllRows(Product.EntityId)).ToDictionary(r => r.GetProperty("Id").GetGuid());
        var rows = await Catalog.AllRows(Product.EntityId);
        Assert.Equal(40, rows.Count);
        foreach (var row in rows)
        {
            var full = admin[row.GetProperty("Id").GetGuid()];
            var expected = CategoryName(full) == "Tools" ? "Tools" : null;
            Assert.Equal(expected, CategoryName(row));
            Assert.True(row.TryGetProperty("Category.Name", out _));      // the path is readable, only its value is filtered
        }
        Assert.Contains(rows, r => CategoryName(r) == "Tools");

        var codes = await Catalog.AllRows(Product.EntityId, """{"select":["Id","Category.Code"]}""");
        Assert.All(codes, r => Assert.True(r.GetProperty("Category.Code").ValueKind == JsonValueKind.Null
                                           || r.GetProperty("Category.Code").GetString() == TestRoles.PublicCategoryCode));
    }

    [Fact]
    public async Task ObjectLevelCategoryRead_FilterSortGroupCannotProbeHiddenTargets()
    {
        var admin = await stack.Admin.AllRows(Product.EntityId);
        Assert.Contains(admin, r => CategoryName(r) == "Electronics");
        Assert.Empty(await Catalog.Ids(Product.EntityId, """{"filter":{"field":"Category.Name","op":"eq","value":"Electronics"}}"""));
        Assert.Empty(await Catalog.Ids(Product.EntityId, """{"filter":{"field":"Category.Name","op":"startsWith","value":"E"}}"""));
        Assert.Empty(await Catalog.Ids(Product.EntityId, """{"filter":{"field":"Category.Code","op":"in","values":["ELE","OFF","GAR","SAF"]}}"""));

        // Hidden categories behave exactly like "no category".
        var hiddenOrNone = admin.Where(r => CategoryName(r) != "Tools").Select(r => r.GetProperty("Id").GetGuid()).ToHashSet();
        Assert.Equal(hiddenOrNone, await Catalog.Ids(Product.EntityId, """{"filter":{"field":"Category.Name","op":"isNull"}}"""));

        var groups = await (await Catalog.PostJson(QueryUrl(Product.EntityId), """{"groupBy":"Category.Name"}""")).Json();
        var keys = groups.Groups().Select(g => g.TryGetProperty("key", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() : null).ToList();
        Assert.Equal(["Tools", null], keys);
        Assert.Equal(admin.Count(r => CategoryName(r) == "Tools"), groups.Groups()[0].GetProperty("count").GetInt64());
        Assert.Equal(40, groups.Groups().Sum(g => g.GetProperty("count").GetInt64()));

        // Sorting by the path orders hidden targets like NULLs (last), never by their real names.
        var sorted = await Catalog.AllRows(Product.EntityId, """{"sort":[{"field":"Category.Name"}],"select":["Id","Category.Name"],"take":7}""");
        Assert.Equal(40, sorted.Count);
        var firstNull = sorted.FindIndex(r => CategoryName(r) is null);
        Assert.All(sorted.Skip(firstNull), r => Assert.Null(CategoryName(r)));
    }

    [Fact]
    public async Task ObjectLevelCategoryRead_LookupAndGetRespectTheReadPredicate()
    {
        var lookup = await (await Catalog.GetAsync(LookupUrl(Category.EntityId))).Json();
        Assert.Equal(["Tools"], lookup.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("Name").GetString()));
        Assert.Empty((await (await Catalog.GetAsync(LookupUrl(Category.EntityId, "Elec"))).Json()).GetProperty("items").EnumerateArray());

        var categories = await stack.Admin.AllRows(Category.EntityId);
        var hidden = categories.First(c => c.GetProperty("Name").GetString() == "Electronics").GetProperty("Id").GetGuid();
        var visible = categories.First(c => c.GetProperty("Name").GetString() == "Tools").GetProperty("Id").GetGuid();
        var missing = await (await Catalog.GetAsync(DataUrl(Category.EntityId, Guid.CreateVersion7()))).Problem(HttpStatusCode.NotFound);
        Assert.Equal(missing, await (await Catalog.GetAsync(DataUrl(Category.EntityId, hidden))).Problem(HttpStatusCode.NotFound));
        await (await Catalog.GetAsync(DataUrl(Category.EntityId, visible))).Json();

        var counts = await (await Catalog.PostJson(QueryUrl(Category.EntityId), """{"aggregates":[{"field":"Name","fn":"count"}]}""")).Json();
        Assert.Equal(1, Assert.Single(counts.Groups()).GetProperty("count").GetInt64());
    }
}
