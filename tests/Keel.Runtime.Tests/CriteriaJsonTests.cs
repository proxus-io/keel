using System.Text;
using Keel.Runtime.Json;

namespace Keel.Runtime.Tests;

public sealed class CriteriaJsonTests
{
    [Theory]
    [InlineData("""{"field":"Name","op":"contains","value":"x"}""")]
    [InlineData("""{"field":"OwnerId","op":"eq","var":"currentUserId"}""")]
    [InlineData("""{"field":"Status","op":"in","values":["Open",1,{"var":"today"}]}""")]
    [InlineData("""{"field":"Price","op":"between","low":1.50,"high":9e3}""")]
    [InlineData("""{"field":"Note","op":"isNull"}""")]
    [InlineData("""{"field":"Note","op":"isNotNull"}""")]
    [InlineData("""{"const":true}""")]
    [InlineData("""{"not":{"const":false}}""")]
    [InlineData("""{"and":[{"or":[{"field":"A","op":"ne","value":null},{"field":"B","op":"ge","value":false}]},{"field":"C","op":"lt","value":-12345678901234567890.123}]}""")]
    [InlineData("""{"and":[]}""")]
    public void RoundTrip_IsLossless(string json)
    {
        var node = CriteriaJson.Parse(json);
        Assert.Equal(json, CriteriaJson.ToJson(node));
        Assert.Equal(json, CriteriaJson.ToJson(CriteriaJson.Parse(CriteriaJson.ToJson(node))));
    }

    [Fact]
    public void Parse_IsOrderIndependent_AndKeepsNumbersAsInvariantText()
    {
        var node = Assert.IsType<CompareNode>(CriteriaJson.Parse("""{"value":0.10,"op":"gt","field":"Price"}"""));
        Assert.Equal(("Price", CompareOperator.Gt, OperandKind.Number, "0.10"), (node.Field, node.Operator, node.Value.Kind, node.Value.Text));
    }

    [Fact]
    public void Builder_And_Json_Agree()
    {
        var built = Crit.And(Crit.IsCurrentUser("OwnerId"), Crit.Not(Crit.IsNull("CategoryId")), Crit.In("Status", Operand.Of(1), Operand.Of("Active")));
        Assert.Equal("""{"and":[{"field":"OwnerId","op":"eq","var":"currentUserId"},{"not":{"field":"CategoryId","op":"isNull"}},{"field":"Status","op":"in","values":[1,"Active"]}]}""",
            CriteriaJson.ToJson(built));
    }

    [Theory]
    [InlineData("""{"field":"A","op":"eq"}""", "requires exactly one of 'value' or 'var'", "$")]
    [InlineData("""{"field":"A","op":"eq","value":1,"var":"now"}""", "requires exactly one", "$")]
    [InlineData("""{"field":"A","op":"isNull","value":1}""", "requires no operands", "$")]
    [InlineData("""{"field":"A","op":"between","low":1}""", "requires 'low' and 'high'", "$")]
    [InlineData("""{"field":"A","op":"in","values":[]}""", "at least one value", "$.values")]
    [InlineData("""{"field":"A","op":"like","value":"x"}""", "Unknown operator", "$.op")]
    [InlineData("""{"field":"A","op":"eq","var":"secret"}""", "Unknown variable", "$.var")]
    [InlineData("""{"field":"A","op":"eq","value":1,"extra":1}""", "Unknown property 'extra'", "$")]
    [InlineData("""{"field":"A","field":"B","op":"eq","value":1}""", "Duplicate property 'field'", "$")]
    [InlineData("""{"and":[{"const":true}],"or":[]}""", "exactly one of 'and'", "$")]
    [InlineData("""{"and":[{"const":true}],"field":"A"}""", "exactly one of 'and'", "$")]
    [InlineData("""{"and":[{"const":1}]}""", "Expected true or false", "$.and[0].const")]
    [InlineData("""{"or":[{"const":true},{"field":"A","op":"eq","value":[1]}]}""", "Expected a string, number, boolean or null", "$.or[1].value")]
    [InlineData("""{"not":[]}""", "Expected a criteria object", "$.not")]
    [InlineData("""{"field":1,"op":"eq","value":1}""", "Expected a string", "$.field")]
    [InlineData("""{"field":"A","op":"in","values":[{"var":"now","x":1}]}""", "end of variable operand", "$.values[0]")]
    [InlineData("""{"field":"A","op":"eq","value":1} {}""", "Malformed JSON", "$")]
    [InlineData("""{"field":"A","op":"eq","value":1""", "Malformed JSON", "$.value")]
    [InlineData("""[]""", "Expected a criteria object", "$")]
    public void Invalid_Shapes_AreRejectedWithPath(string json, string message, string path)
    {
        var ex = Assert.Throws<CriteriaFormatException>(() => CriteriaJson.Parse(json));
        Assert.Contains(message, ex.Message);
        Assert.Equal(path, ex.Path);
        Assert.Equal(400, ex.StatusCode);
    }

    private static string Nested(int depth)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < depth - 1; i++) sb.Append("""{"not":""");
        sb.Append("""{"const":true}""");
        for (var i = 0; i < depth - 1; i++) sb.Append('}');
        return sb.ToString();
    }

    [Fact]
    public void Depth_Limit()
    {
        Assert.IsType<NotNode>(CriteriaJson.Parse(Nested(JsonLimits.MaxDepth)));
        var ex = Assert.Throws<CriteriaFormatException>(() => CriteriaJson.Parse(Nested(JsonLimits.MaxDepth + 1)));
        Assert.Contains("nesting exceeds 32", ex.Message);
        Assert.StartsWith("$.not.not.not", ex.Path);
    }

    [Fact]
    public void Depth_Limit_WithGroups()
    {
        var sb = new StringBuilder();
        for (var i = 0; i < 40; i++) sb.Append("""{"and":[""");
        sb.Append("""{"const":true}""");
        for (var i = 0; i < 40; i++) sb.Append("]}");
        var ex = Assert.Throws<CriteriaFormatException>(() => CriteriaJson.Parse(sb.ToString()));
        Assert.Contains("nesting exceeds", ex.Message);
    }

    [Fact]
    public void Node_Limit()
    {
        string Group(int children) => """{"or":[""" + string.Join(",", Enumerable.Repeat("""{"const":false}""", children)) + "]}";
        Assert.IsType<GroupNode>(CriteriaJson.Parse(Group(JsonLimits.MaxNodes - 1)));
        var ex = Assert.Throws<CriteriaFormatException>(() => CriteriaJson.Parse(Group(JsonLimits.MaxNodes)));
        Assert.Contains("exceeds 1000 nodes", ex.Message);
        Assert.Equal("$.or[999]", ex.Path);
    }

    [Fact]
    public void InValues_Limit()
    {
        string In(int n) => """{"field":"A","op":"in","values":[""" + string.Join(",", Enumerable.Range(0, n)) + "]}";
        Assert.Equal(1000, Assert.IsType<InNode>(CriteriaJson.Parse(In(1000))).Values.Count);
        var ex = Assert.Throws<CriteriaFormatException>(() => CriteriaJson.Parse(In(1001)));
        Assert.Contains("exceeds 1000 values", ex.Message);
        Assert.Equal("$.values", ex.Path);
    }

    [Fact]
    public void String_Limit()
    {
        string Value(string s) => """{"field":"A","op":"eq","value":""" + "\"" + s + "\"}";
        Assert.IsType<CompareNode>(CriteriaJson.Parse(Value(new string('x', 4096))));
        var ex = Assert.Throws<CriteriaFormatException>(() => CriteriaJson.Parse(Value(new string('x', 4097))));
        Assert.Contains("exceeds 4096 characters", ex.Message);
        Assert.Equal("$.value", ex.Path);
        // Escaped input is measured after unescaping.
        Assert.Throws<CriteriaFormatException>(() => CriteriaJson.Parse(Value(string.Concat(Enumerable.Repeat("\\u0041", 4097)))));
        var field = Assert.Throws<CriteriaFormatException>(() => CriteriaJson.Parse("""{"field":""" + "\"" + new string('f', 5000) + "\",\"op\":\"isNull\"}"));
        Assert.Equal("$.field", field.Path);
    }

    [Fact]
    public void Number_Literal_Limit()
    {
        var ex = Assert.Throws<CriteriaFormatException>(() => CriteriaJson.Parse("""{"field":"A","op":"eq","value":""" + new string('9', 200) + "}"));
        Assert.Contains("Number literal is too long", ex.Message);
    }
}
