using System.Text.Json;
using Keel.Runtime.Dashboards.Expressions;
using Keel.Tests.Shared;

namespace Keel.Runtime.Tests.Dashboards;

/// <summary>
/// The C# parser / checker of dashboard expressions: every "check" vector of the shared fixture
/// (<c>web/packages/keel-react/tests/fixtures/dashboard-expressions.json</c>, also run by vitest) plus edge cases of the grammar.
/// </summary>
public sealed class DashboardExpressionTests
{
    private static JsonElement Fixture()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(FoldVectors.RepoRoot(), "web", "packages", "keel-react", "tests", "fixtures",
            "dashboard-expressions.json")));
        return doc.RootElement.Clone();
    }

    /// <summary>(index, source) of every check vector (the index keys the vector in <see cref="Fixture"/>).</summary>
    public static TheoryData<int, string> CheckVectors()
    {
        var data = new TheoryData<int, string>();
        var i = 0;
        foreach (var v in Fixture().GetProperty("check").EnumerateArray()) data.Add(i++, v.GetProperty("source").GetString()!);
        return data;
    }

    private static ExprContext Context(JsonElement c)
    {
        static string[] Strings(JsonElement e) => [.. e.EnumerateArray().Select(x => x.GetString()!)];
        if (c.GetProperty("kind").GetString() == "row")
            return new RowExprContext(c.TryGetProperty("fields", out var fields) ? Strings(fields) : null);
        Dictionary<string, IReadOnlyList<string>>? dependencies = null;
        if (c.TryGetProperty("dependencies", out var deps))
            dependencies = deps.EnumerateObject().ToDictionary(p => p.Name, p => (IReadOnlyList<string>)Strings(p.Value), StringComparer.Ordinal);
        return new QueryExprContext(Strings(c.GetProperty("refs")), c.TryGetProperty("self", out var self) ? self.GetString() : null, dependencies);
    }

    [Theory]
    [MemberData(nameof(CheckVectors))]
    public void SharedVector(int index, string source)
    {
        var v = Fixture().GetProperty("check")[index];
        var error = DashboardExpression.Check(source, Context(v.GetProperty("context")));
        var expected = v.GetProperty("error");
        if (expected.ValueKind == JsonValueKind.Null)
        {
            Assert.Null(error);
            return;
        }
        Assert.NotNull(error);
        Assert.Equal((expected.GetProperty("code").GetString(), expected.GetProperty("at").GetInt32()), (error.Code, error.At));
    }

    [Fact]
    public void Fixture_HasCheckVectors() => Assert.True(Fixture().GetProperty("check").GetArrayLength() >= 30);

    private static readonly QueryExprContext Query = new(["A", "B", "C"], "D");
    private static readonly RowExprContext Row = new();

    [Theory]
    // Precedence and associativity.
    [InlineData("1 + 2 * 3 ^ -2 % 4", null, 0)]
    [InlineData("not a == b and c != d or !e && f || g", null, 0)]
    [InlineData("-(-(1))", null, 0)]
    [InlineData("2^-1", null, 0)]
    [InlineData("a <= b", null, 0)]
    [InlineData("(1 < 2) < 3", null, 0)]
    [InlineData("1 == 2 == 3", "syntax", 7)]
    [InlineData("1 + not x", "syntax", 4)]
    [InlineData("+1", "syntax", 0)]
    [InlineData("1 = 2", "syntax", 2)]
    [InlineData("a & b", "syntax", 2)]
    [InlineData("a | b", "syntax", 2)]
    // Literals.
    [InlineData("'it\\'s' + \"a\\\"b\" + 'tab\\t\\n\\\\'", null, 0)]
    [InlineData("'bad \\x'", "syntax", 5)]
    [InlineData("\"open", "syntax", 0)]
    [InlineData("1e5 + 2E-3 + 3.25e+2", null, 0)]
    [InlineData("1.", "syntax", 1)]
    [InlineData("1e", "syntax", 1)]
    [InlineData("12abc", "syntax", 2)]
    [InlineData("true or false or null == null", null, 0)]
    [InlineData("True", null, 0)]
    // Fields.
    [InlineData("[Sum(Price)] * [a b]", null, 0)]
    [InlineData("[]", "syntax", 0)]
    [InlineData("_x1 + And", null, 0)]
    [InlineData("é", "syntax", 0)]
    [InlineData("Price Quantity", "syntax", 6)]
    // Calls.
    [InlineData("round (x , 2)", null, 0)]
    [InlineData("coalesce(a)", "arity", 0)]
    [InlineData("coalesce(a, b, c, d, e)", null, 0)]
    [InlineData("min()", "arity", 0)]
    [InlineData("min(a, b, c)", null, 0)]
    [InlineData("pow(a)", "arity", 0)]
    [InlineData("movingavg(x, 3, 4)", "arity", 0)]
    [InlineData("abs(x,)", "syntax", 6)]
    [InlineData("abs(x y)", "syntax", 6)]
    [InlineData("1 + abs(foo(1))", "unknownFunction", 8)]
    [InlineData("true(1)", "syntax", 4)]
    [InlineData("not(x)", null, 0)]
    // Whitespace and the end of input.
    [InlineData("   ", "syntax", 3)]
    [InlineData("a +  ", "syntax", 5)]
    [InlineData("\ta\n*\r\nb ", null, 0)]
    public void Row_Grammar(string source, string? code, int at)
    {
        var error = DashboardExpression.Check(source, Row);
        Assert.Equal((code, code is null ? 0 : at), (error?.Code, error?.At ?? 0));
    }

    [Theory]
    [InlineData("$A.count + $B['x y'] + $C[\"q\"]", null, 0)]
    [InlineData("$A.", "syntax", 2)]
    [InlineData("$A[x]", "syntax", 2)]
    [InlineData("$A['x'", "syntax", 6)]
    [InlineData("$A . x", "syntax", 3)]
    [InlineData("$1", "syntax", 0)]
    [InlineData("$a", "unknownRef", 0)]
    [InlineData("$A + $D", "cycle", 5)]
    [InlineData("$D", "cycle", 0)]
    [InlineData("$A + [x]", "fieldInQuery", 5)]
    [InlineData("avg($A) / sum($B) + $E", "unknownRef", 20)]
    [InlineData("$E + foo()", "unknownRef", 0)]
    [InlineData("foo($E)", "unknownFunction", 0)]
    public void Query_Context(string source, string? code, int at)
    {
        var error = DashboardExpression.Check(source, Query);
        Assert.Equal((code, code is null ? 0 : at), (error?.Code, error?.At ?? 0));
    }

    [Fact]
    public void Cycles_ThroughDependencies_AtTheFirstRefReachingSelf()
    {
        var deps = new Dictionary<string, IReadOnlyList<string>> { ["B"] = ["C"], ["C"] = ["E"], ["E"] = ["D"], ["F"] = ["F"] };
        var context = new QueryExprContext(["A", "B", "C", "D", "E", "F"], "D", deps);
        Assert.Null(DashboardExpression.Check("$A + $F", context)); // a cycle elsewhere is the other query's error
        var error = DashboardExpression.Check("$A * 2 + $B", context);
        Assert.Equal((ExprCodes.Cycle, 9, 2), (error?.Code, error?.At, error?.Length));
        Assert.Null(DashboardExpression.Check("$B", context with { Dependencies = null }));
    }

    [Fact]
    public void Limits_TooLong_AndTooDeep()
    {
        var longest = "1" + string.Concat(Enumerable.Repeat("+1", 511)) + " ";
        Assert.Equal(1024, longest.Length);
        Assert.Null(DashboardExpression.Check(longest, Row));
        var error = DashboardExpression.Check(longest + "1", Row);
        Assert.Equal((ExprCodes.TooLong, 1024), (error?.Code, error?.At));

        Assert.Null(DashboardExpression.Check(new string('(', 64) + "1" + new string(')', 64), Row));
        error = DashboardExpression.Check(new string('(', 65) + "1" + new string(')', 65), Row);
        Assert.Equal((ExprCodes.TooDeep, 64), (error?.Code, error?.At));
        error = DashboardExpression.Check(new string('-', 65) + "1", Row);
        Assert.Equal((ExprCodes.TooDeep, 64), (error?.Code, error?.At));
        error = DashboardExpression.Check(string.Concat(Enumerable.Repeat("abs(", 65)) + "1" + new string(')', 65), Row);
        Assert.Equal((ExprCodes.TooDeep, 64 * 4 + 3), (error?.Code, error?.At));
        Assert.Null(DashboardExpression.Check(string.Join("^", Enumerable.Repeat("2", 65)), Row));
        error = DashboardExpression.Check(string.Join("^", Enumerable.Repeat("2", 66)), Row);
        Assert.Equal((ExprCodes.TooDeep, 129), (error?.Code, error?.At));
    }

    [Fact]
    public void Parse_ReturnsTheTree_AndWhatItUses()
    {
        var parsed = DashboardExpression.Parse("if($A.x > 2, $B, $A) * -2 ^ 2 + Price");
        Assert.Null(parsed.Error);
        Assert.Equal(["A", "B"], parsed.Info!.Refs);
        Assert.Equal(["Price"], parsed.Info.Fields);
        Assert.Equal(["if"], parsed.Info.Functions);
        var sum = Assert.IsType<ExprBinary>(parsed.Ast);
        Assert.Equal(("+", 30), (sum.Op, sum.At));
        var product = Assert.IsType<ExprBinary>(sum.Left);
        var call = Assert.IsType<ExprCall>(product.Left);
        Assert.Equal(("if", 0, 20, 3), (call.Name, call.At, call.Length, call.Args.Count));
        Assert.Equal(new ExprRef("A", "x", 3, 4), Assert.IsType<ExprBinary>(call.Args[0]).Left);
        var negative = Assert.IsType<ExprUnary>(product.Right); // -2 ^ 2 = -(2 ^ 2)
        Assert.Equal("^", Assert.IsType<ExprBinary>(negative.Arg).Op);
        Assert.Equal(new ExprString("a'b", 0), DashboardExpression.Parse("'a\\'b'").Ast);
    }

    [Fact]
    public void Errors_FormatCodeAndOffset() =>
        Assert.Equal("Unexpected character '.' (syntax at 8).", DashboardExpression.Check("1.5e3 + .5", Row)!.ToString());
}
