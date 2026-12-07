using static Keel.Integration.Tests.Http;

namespace Keel.Integration.Tests;

/// <summary>(5) Group/count leaks: the read predicate is applied before grouping, so counts and aggregates only include rows
/// the caller can read, and hidden members can neither be grouped nor aggregated.</summary>
public sealed class GroupLeakTests(KeelStack stack)
{
    private HttpClient Own => stack.Client(DemoTenants.Alice, DemoTenants.TenantA, TestRoles.OwnProducts);

    private async Task<List<JsonElement>> OwnRowsAsAdmin() =>
        [.. (await stack.Admin.AllRows(Product.EntityId)).Where(r => r.GetProperty("OwnerId").GetGuid() == DemoTenants.Alice)];

    [Fact]
    public async Task Totals_CountAndAggregateOnlyReadableRows()
    {
        var own = await OwnRowsAsAdmin();
        Assert.Equal(20, own.Count);
        var totals = await (await Own.PostJson(QueryUrl(Product.EntityId),
            """{"aggregates":[{"field":"Price","fn":"sum"},{"field":"Stock","fn":"max"},{"field":"Price","fn":"min"},{"field":"Id","fn":"count"}]}""")).Json();
        var total = Assert.Single(totals.Groups());
        var aggregates = total.GetProperty("aggregates");
        Assert.Equal(20, total.GetProperty("count").GetInt64());
        Assert.Equal(own.Sum(r => r.GetProperty("Price").GetDecimal()), aggregates.GetProperty("Sum(Price)").GetDecimal());
        Assert.Equal(own.Min(r => r.GetProperty("Price").GetDecimal()), aggregates.GetProperty("Min(Price)").GetDecimal());
        Assert.Equal(own.Max(r => r.GetProperty("Stock").GetInt32()), aggregates.GetProperty("Max(Stock)").GetInt32());
        Assert.Equal(20, aggregates.GetProperty("Count(Id)").GetInt64());
    }

    [Theory]
    [InlineData("Status")]
    [InlineData("CategoryId")]
    [InlineData("Category.Name")]
    [InlineData("OwnerId")]
    public async Task GroupBy_CountsOnlyReadableRows(string field)
    {
        var own = await OwnRowsAsAdmin();
        var result = await (await Own.PostJson(QueryUrl(Product.EntityId), $$"""{"groupBy":"{{field}}","aggregates":[{"field":"Price","fn":"sum"}]}""")).Json();
        static string Key(JsonElement e) => e.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? "<null>" : e.ToString();
        var expected = own.GroupBy(r => Key(r.TryGetProperty(field, out var v) ? v : default))
            .ToDictionary(g => g.Key, g => (Count: (long)g.Count(), Sum: g.Sum(r => r.GetProperty("Price").GetDecimal())));
        var actual = result.Groups().ToDictionary(g => Key(g.TryGetProperty("key", out var k) ? k : default),
            g => (Count: g.GetProperty("count").GetInt64(), Sum: g.GetProperty("aggregates").GetProperty("Sum(Price)").GetDecimal()));
        Assert.Equal(expected.OrderBy(p => p.Key), actual.OrderBy(p => p.Key));
        if (field == "OwnerId") Assert.Equal(DemoTenants.Alice.ToString(), Assert.Single(actual).Key);
    }

    [Fact]
    public async Task FilteredGroups_CannotReachUnreadableRows()
    {
        // Filters that "select" foreign rows yield empty groups instead of revealing their counts.
        var foreign = $$$"""{"filter":{"field":"OwnerId","op":"eq","value":"{{{DemoTenants.Admin}}}"},"aggregates":[{"field":"Price","fn":"sum"}]}""";
        var total = Assert.Single((await (await Own.PostJson(QueryUrl(Product.EntityId), foreign)).Json()).Groups());
        Assert.Equal(0, total.GetProperty("count").GetInt64());
        Assert.Equal(JsonValueKind.Null, total.GetProperty("aggregates").GetProperty("Sum(Price)").ValueKind);

        var byStatus = await (await Own.PostJson(QueryUrl(Product.EntityId),
            $$$"""{"filter":{"field":"OwnerId","op":"ne","value":"{{{DemoTenants.Alice}}}"},"groupBy":"Status"}""")).Json();
        Assert.Empty(byStatus.Groups());
    }

    [Fact]
    public async Task HiddenMember_CannotBeGroupedOrAggregated()
    {
        foreach (var body in new[]
                 {
                     """{"groupBy":"Cost"}""", """{"aggregates":[{"field":"Cost","fn":"sum"}]}""",
                     """{"aggregates":[{"field":"Cost","fn":"count"}]}""", """{"groupBy":"Status","aggregates":[{"field":"Cost","fn":"max"}]}""",
                 })
            Assert.Equal(string.Format(UnknownField, "Cost"),
                await (await Own.PostJson(QueryUrl(Product.EntityId), body)).Problem(HttpStatusCode.BadRequest));
    }

    [Fact]
    public async Task Lookup_And_ListCounts_AgreeWithReadableRows()
    {
        var rows = await Own.AllRows(Product.EntityId, """{"take":3}""");
        Assert.Equal(20, rows.Count);
        Assert.Equal(20, rows.Select(r => r.GetProperty("Id").GetGuid()).Distinct().Count());
        var lookup = await (await Own.GetAsync(LookupUrl(Product.EntityId, "item"))).Json();
        Assert.Equal(20, lookup.GetProperty("items").GetArrayLength());
    }
}
