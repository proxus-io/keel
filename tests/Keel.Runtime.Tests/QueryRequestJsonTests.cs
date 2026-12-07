using Keel.Runtime.Json;

namespace Keel.Runtime.Tests;

public sealed class QueryRequestJsonTests
{
    [Fact]
    public void Parse_AllProperties()
    {
        var r = QueryRequestJson.Parse("""
            {"filter":{"field":"Name","op":"contains","value":"dr"},"sort":[{"field":"Price","desc":true},{"field":"Name"}],
             "select":["Name","Category.Name"],"groupBy":"Status","aggregates":[{"field":"Price","fn":"sum"},{"fn":"count","field":"Id"}],
             "take":25,"after":"abc","from":"2026-12-01T00:00:00Z","to":"2026-12-02T03:00:00+03:00"}
            """);
        Assert.IsType<CompareNode>(r.Filter);
        Assert.Equal([new SortSpec("Price", true), new SortSpec("Name")], r.Sort);
        Assert.Equal(["Name", "Category.Name"], r.Select);
        Assert.Equal("Status", r.GroupBy);
        Assert.Equal([new AggregateSpec("Price", AggregateFunction.Sum), new AggregateSpec("Id", AggregateFunction.Count)], r.Aggregates);
        Assert.Equal((25, "abc"), (r.Take, r.After));
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), r.From);
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero), r.To);
        Assert.Equal(TimeSpan.Zero, r.To!.Value.Offset);
    }

    [Fact]
    public void Defaults_And_Nulls()
    {
        var r = QueryRequestJson.Parse("""{"filter":null,"select":null,"after":null}""");
        Assert.Null(r.Filter);
        Assert.Null(r.Select);
        Assert.Empty(r.Sort);
        Assert.Equal(100, r.Take);
        Assert.Equal(100, QueryRequestJson.Parse("{}").Take);
    }

    [Fact]
    public void RoundTrip()
    {
        const string json = """{"filter":{"field":"Price","op":"between","low":1,"high":2},"sort":[{"field":"Name","desc":true}],"select":["Name"],"groupBy":"Status","aggregates":[{"field":"Price","fn":"avg"}],"take":7,"after":"c","from":"2026-12-01T00:00:00.0000000Z","to":"2026-12-02T00:00:00.0000000Z"}""";
        Assert.Equal(json, QueryRequestJson.ToJson(QueryRequestJson.Parse(json)));
    }

    [Theory]
    [InlineData("""{"limit":5}""", "Unknown property 'limit'", "$")]
    [InlineData("""{"take":5,"take":6}""", "Duplicate property 'take'", "$")]
    [InlineData("""{"take":"5"}""", "Expected an integer", "$.take")]
    [InlineData("""{"take":1.5}""", "Expected an integer", "$.take")]
    [InlineData("""{"sort":[{"field":"A","dir":"asc"}]}""", "Unknown property 'dir'", "$.sort[0]")]
    [InlineData("""{"sort":[{"field":"A","field":"B"}]}""", "Duplicate property 'field'", "$.sort[0]")]
    [InlineData("""{"sort":[{"desc":true}]}""", "Missing 'field'", "$.sort[0]")]
    [InlineData("""{"aggregates":[{"field":"A","fn":"median"}]}""", "Unknown aggregate function", "$.aggregates[0].fn")]
    [InlineData("""{"from":"yesterday"}""", "ISO-8601", "$.from")]
    [InlineData("""{"filter":{"field":"A","op":"nope","value":1}}""", "Unknown operator", "$.filter.op")]
    [InlineData("""{"filter":{"and":[{"field":"A","op":"eq","bad":1}]}}""", "Unknown property 'bad'", "$.filter.and[0]")]
    public void Invalid_IsRejected(string json, string message, string path)
    {
        var ex = Assert.Throws<CriteriaFormatException>(() => QueryRequestJson.Parse(json));
        Assert.Contains(message, ex.Message);
        Assert.Equal(path, ex.Path);
    }

    [Fact]
    public void Limits()
    {
        var sorts = string.Join(",", Enumerable.Range(0, JsonLimits.MaxSortSpecs + 1).Select(i => $$"""{"field":"F{{i}}"}"""));
        Assert.Contains("exceeds 16 items", Assert.Throws<CriteriaFormatException>(() => QueryRequestJson.Parse($$"""{"sort":[{{sorts}}]}""")).Message);
        var select = string.Join(",", Enumerable.Range(0, JsonLimits.MaxSelect + 1).Select(i => $"\"F{i}\""));
        Assert.Contains("exceeds 256 items", Assert.Throws<CriteriaFormatException>(() => QueryRequestJson.Parse($$"""{"select":[{{select}}]}""")).Message);
        var after = new string('a', JsonLimits.MaxStringLength + 1);
        Assert.Equal("$.after", Assert.Throws<CriteriaFormatException>(() => QueryRequestJson.Parse($$"""{"after":"{{after}}"}""")).Path);
        var deep = string.Concat(Enumerable.Repeat("""{"not":""", 40)) + """{"const":true}""" + new string('}', 40);
        Assert.Contains("nesting", Assert.Throws<CriteriaFormatException>(() => QueryRequestJson.Parse($$"""{"filter":{{deep}}}""")).Message);
    }
}
