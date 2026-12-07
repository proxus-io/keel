using Keel.Runtime.Data;
using Keel.Runtime.Text;
using Keel.Security;
using static Keel.Runtime.Tests.SqlAssert;

namespace Keel.Runtime.Tests;

/// <summary>Golden SQL of the user-facing sort collation: text sort keys are ordered and keyset-compared under the collation, equality
/// stays code point; non-text keys, filters and ClickHouse are unchanged.</summary>
public sealed class SortCollationSqlTests
{
    private static readonly EntityDescriptor P = Product.Descriptor;
    private static readonly CriteriaContext Tr = Context with { SortCollation = "tr-x-icu" };

    [Fact]
    public void Rows_order_and_keyset_compare_text_under_the_collation()
    {
        var sales = As(P, SampleRoles.Sales);
        var request = new QueryRequest { Select = ["Name"], Sort = [new("Category.Name", true), new("Price")] };
        var page = Postgres.BuildRows(P, request, sales, Tr).Page!;
        var after = Postgres.BuildRows(P, new QueryRequest { Select = ["Name"], Sort = request.Sort,
            After = page.CreateCursor(["x", "Çay", 10m, Key]) }, sales, Tr);
        Assert.Contains("""((j1."name" COLLATE "tr-x-icu") < $2 OR j1."name" IS NULL) OR (j1."name" = $2 AND t."price" > $3)""", after.Sql);
        Assert.Contains("""ORDER BY (j1."name" COLLATE "tr-x-icu") DESC NULLS LAST, t."price" ASC, t."id" ASC""", after.Sql);

        // A cursor is bound to its collation.
        Assert.Throws<KeelQueryException>(() => Postgres.BuildRows(P, new QueryRequest { Select = ["Name"], Sort = request.Sort,
            After = page.CreateCursor(["x", "Çay", 10m, Key]) }, sales, Context));
    }

    [Fact]
    public void Lookup_and_groups_sort_display_text_under_the_collation()
    {
        var lookup = Postgres.BuildLookup(P, "ç", 20, Admin(P), Tr);
        Assert.Contains("""ORDER BY (t."name" COLLATE "tr-x-icu") ASC, t."id" ASC""", lookup.Sql);
        Assert.Contains("""lower(t."name" COLLATE "pg_c_utf8") LIKE""", lookup.Sql);
        var groups = Postgres.BuildGroups(P, new QueryRequest { GroupBy = "Category.Name" }, Admin(P), Tr);
        Assert.Contains("""GROUP BY j1."name" ORDER BY (j1."name" COLLATE "tr-x-icu") ASC NULLS LAST""", groups.Sql);
    }

    [Fact]
    public void Dialects_without_collations_keep_byte_order() =>
        Assert.Equal("x", ((ISqlDialect)ClickHouseDialect.Instance).Collate("x", "tr-x-icu"));

    [Theory]
    [InlineData("tr-TR", "tr-TR-x-icu")]
    [InlineData("tr-CY", "tr-x-icu")]
    [InlineData("sr-Latn-RS", "sr-Latn-RS-x-icu")]
    [InlineData("sr-Latn-ME", "sr-Latn-x-icu")]
    [InlineData("zh-Hant-TW", "zh-TW-x-icu")]
    [InlineData("xx", "und-x-icu")]
    [InlineData(null, "und-x-icu")]
    public void Locales_pick_the_most_specific_available_collation(string? locale, string expected)
    {
        var available = new HashSet<string> { "und-x-icu", "tr-x-icu", "tr-TR-x-icu", "sr-Latn-x-icu", "sr-Latn-RS-x-icu", "zh-TW-x-icu" };
        Assert.Equal(expected, SortCollations.For(locale, available));
    }
}
