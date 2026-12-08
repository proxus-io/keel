using Keel.Runtime.Dashboards;
using Keel.Runtime.Query;
using Keel.Runtime.Security;
using Keel.Security;
using Sample.Inventory;
using Sample.Security;

namespace Keel.Runtime.Tests.Dashboards;

/// <summary>Expression queries and widget transformations in runtime dashboard documents: strict JSON, canonical round trip and rules.</summary>
public sealed class DashboardTransformationTests
{
    /// <summary>Canonical form (the writer's member order): every transformation kind once.</summary>
    internal const string Doc = """
        {"schema":"keel.dashboard/v1","title":"Expr","time":{"from":"now-24h"},
         "elements":{
           "w1":{"type":"table","queries":[
               {"ref":"A","hidden":true,"source":"entity","entity":"ENTITY","groupBy":"Name","aggregates":[{"field":"Price","fn":"sum"}]},
               {"ref":"B","hidden":true,"source":"entity","entity":"ENTITY","groupBy":"Name","aggregates":[{"fn":"count"}]},
               {"ref":"C","source":"expression","expression":"$A[\"Sum(Price)\"] / $B.count","name":{"en":"Average","tr":"Ortalama"},"unit":"currency"},
               {"ref":"D","source":"expression","expression":"round($C, 2)"}],
             "transformations":[
               {"kind":"calculateField","expression":"[Sum(Price)] / sum([Sum(Price)]) * 100","alias":"Share","unit":"percent","ref":"A","replace":true},
               {"kind":"filterRows","expression":"Share > 1 and Name != 'x'","ref":"A","disabled":true},
               {"kind":"organize","exclude":["Id"],"rename":{"Name":{"en":"Product","tr":"Ürün"},"Share":"Share %"},"order":["Name","Share"],"ref":"A"},
               {"kind":"sortBy","field":"Share","desc":true},
               {"kind":"limit","count":10,"ref":"C"},
               {"kind":"groupBy","by":["Name"],"aggregates":[{"field":"Share","fn":"sum"},{"field":"Share","fn":"last"}],"ref":"A"},
               {"kind":"join","on":"Name","mode":"inner"},
               {"kind":"reduce","calcs":["lastNotNull","mean","range"]},
               {"kind":"pivot","row":"Name","column":"Category","value":"Share","fn":"avg","ref":"A"},
               {"kind":"join"}]}},
         "layout":{"kind":"grid","sections":[{"id":"main","items":[{"element":"w1","x":0,"y":0,"w":24,"h":8}]}]}}
        """;

    internal static string Sample => Doc.Replace("ENTITY", Product.EntityId, StringComparison.Ordinal);

    private static string Compact(string json)
    {
        using var d = System.Text.Json.JsonDocument.Parse(json);
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var w = new System.Text.Json.Utf8JsonWriter(buffer, new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            d.RootElement.WriteTo(w);
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    [Fact]
    public void RoundTrip_IsCanonical_AndPassesTheRules()
    {
        var doc = DashboardJson.Parse(Sample);
        var json = DashboardJson.ToJson(doc);
        Assert.Equal(Compact(Sample), json);
        Assert.Equal(json, DashboardJson.ToJson(DashboardJson.Parse(json)));
        var widget = doc.Find("w1")!;
        var c = Assert.IsType<ExpressionQuery>(widget.Queries![2]);
        Assert.Equal(("$A[\"Sum(Price)\"] / $B.count", "Ortalama", "currency", (string?)null), (c.Expression, c.Name!.Resolve("tr"), c.Unit, c.EntityId));
        Assert.Equal(["calculateField", "filterRows", "organize", "sortBy", "limit", "groupBy", "join", "reduce", "pivot", "join"],
            widget.Transformations!.Select(t => t.Kind));
        Assert.True(widget.Transformations![1].Disabled);
        DashboardRules.Check(doc);
        var context = CriteriaContext.For(new CurrentUser(Guid.Empty, Guid.Empty, "t", []), DateTimeOffset.UnixEpoch);
        new DashboardValidator(Registry, new SecurityEngine(Registry, SampleRoles.Roles()).For([SampleRoles.Manager]), context).Validate(doc);
    }

    [Theory]
    [InlineData("\"kind\":\"sortBy\",", "\"kind\":\"sortBy\",\"count\":1,", "$.elements.w1.transformations[3]")]
    [InlineData("{\"kind\":\"join\"}", "{\"kind\":\"join\",\"ref\":\"A\"}", "$.elements.w1.transformations[9]")]
    [InlineData("{\"kind\":\"join\"}", "{\"kind\":\"merge\"}", "$.elements.w1.transformations[9].kind")]
    [InlineData("\"mode\":\"inner\"", "\"mode\":\"left\"", "$.elements.w1.transformations[6].mode")]
    [InlineData("\"fn\":\"last\"", "\"fn\":\"median\"", "$.elements.w1.transformations[5].aggregates[1].fn")]
    [InlineData("\"mean\"", "\"avg\"", "$.elements.w1.transformations[7].calcs[1]")]
    [InlineData("\"kind\":\"limit\",\"count\":10", "\"kind\":\"limit\"", "$.elements.w1.transformations[4]")]
    [InlineData("\"kind\":\"limit\",\"count\":10", "\"kind\":\"limit\",\"count\":1.5", "$.elements.w1.transformations[4].count")]
    [InlineData("\"disabled\":true", "\"disabled\":1", "$.elements.w1.transformations[1].disabled")]
    [InlineData("\"source\":\"expression\",\"expression\":\"round($C, 2)\"", "\"source\":\"expression\"", "$.elements.w1.queries[3]")]
    [InlineData("\"expression\":\"round($C, 2)\"", "\"expression\":\"round($C, 2)\",\"entity\":\"x\"", "$.elements.w1.queries[3]")]
    [InlineData("\"aggregates\":[{\"fn\":\"count\"}]", "\"aggregates\":[{\"fn\":\"count\"}],\"unit\":\"x\"", "$.elements.w1.queries[1]")]
    [InlineData("\"source\":\"expression\",\"expression\":\"round", "\"source\":\"formula\",\"expression\":\"round", "$.elements.w1.queries[3].source")]
    public void Parse_IsStrict_NamingThePath(string find, string replace, string path)
    {
        Assert.Contains(find, Sample, StringComparison.Ordinal);
        var ex = Assert.Throws<CriteriaFormatException>(() => DashboardJson.Parse(Sample.Replace(find, replace, StringComparison.Ordinal)));
        Assert.Equal(path, ex.Path);
    }

    [Fact]
    public void Parse_LimitsTransformations()
    {
        var many = string.Join(",", Enumerable.Repeat("{\"kind\":\"join\"}", 21));
        var json = Sample.Replace("{\"kind\":\"join\"}]", many + "]", StringComparison.Ordinal);
        Assert.Equal("$.elements.w1.transformations", Assert.Throws<CriteriaFormatException>(() => DashboardJson.Parse(json)).Path);
    }

    [Theory]
    [InlineData("round($C, 2)", "round($E, 2)", "$.elements.w1.queries[3].expression", "Unknown query '$E' (unknownRef at 6).")]
    [InlineData("round($C, 2)", "round($D, 2)", "$.elements.w1.queries[3].expression", "Query D cannot reference itself (cycle at 6).")]
    [InlineData("round($C, 2)", "round($C, 2", "$.elements.w1.queries[3].expression", "Unexpected end of the expression (syntax at 11).")]
    [InlineData("round($C, 2)", "Round($C)", "$.elements.w1.queries[3].expression", "Unknown function 'Round' (unknownFunction at 0).")]
    [InlineData("round($C, 2)", "round($C, 2, 3)", "$.elements.w1.queries[3].expression", "round(x, digits?) takes 1 to 2 arguments, not 3 (arity at 0).")]
    [InlineData("round($C, 2)", "Price", "$.elements.w1.queries[3].expression", null)]
    [InlineData("\"unit\":\"currency\"", "\"unit\":\"0123456789012345678901234567890123456789012345678901234567890123456789\"", "$.elements.w1.queries[2].unit", null)]
    [InlineData("Share > 1 and", "$A > 1 and", "$.elements.w1.transformations[1].expression", "Query references ($A) are not available in row expressions (refInRow at 0).")]
    [InlineData("* 100\",\"alias\"", "* \",\"alias\"", "$.elements.w1.transformations[0].expression", "Unexpected end of the expression (syntax at 35).")]
    [InlineData("\"alias\":\"Share\"", "\"alias\":\" \"", "$.elements.w1.transformations[0].alias", "The alias has 1 to 64 characters.")]
    [InlineData("\"unit\":\"percent\",\"ref\":\"A\"", "\"unit\":\"percent\",\"ref\":\"Z\"", "$.elements.w1.transformations[0].ref", "Unknown query 'Z'.")]
    [InlineData("\"exclude\":[\"Id\"]", "\"exclude\":[\"\"]", "$.elements.w1.transformations[2].exclude[0]", "A field name has 1 to 128 characters.")]
    [InlineData("\"Share\":\"Share %\"", "\"\":\"Share %\"", "$.elements.w1.transformations[2].rename", null)]
    [InlineData("\"field\":\"Share\",\"desc\"", "\"field\":\"\",\"desc\"", "$.elements.w1.transformations[3].field", null)]
    [InlineData("\"count\":10", "\"count\":0", "$.elements.w1.transformations[4].count", "count is 1 to 10000.")]
    [InlineData("\"count\":10", "\"count\":10001", "$.elements.w1.transformations[4].count", null)]
    [InlineData("\"by\":[\"Name\"]", "\"by\":[]", "$.elements.w1.transformations[5].by", "1 to 10 fields.")]
    [InlineData("\"on\":\"Name\"", "\"on\":\" \"", "$.elements.w1.transformations[6].on", null)]
    [InlineData("\"calcs\":[\"lastNotNull\",\"mean\",\"range\"]", "\"calcs\":[]", "$.elements.w1.transformations[7].calcs", "1 to 10 calcs.")]
    [InlineData("\"column\":\"Category\"", "\"column\":\"\"", "$.elements.w1.transformations[8].column", null)]
    public void Rules_ReportByPath(string find, string replace, string path, string? message)
    {
        Assert.Contains(find, Sample, StringComparison.Ordinal);
        var doc = DashboardJson.Parse(Sample.Replace(find, replace, StringComparison.Ordinal));
        var ex = Assert.Throws<KeelValidationException>(() => DashboardRules.Check(doc));
        Assert.True(ex.Errors.TryGetValue(path, out var messages), string.Join(" | ", ex.Errors.Select(e => e.Key + ": " + string.Join(", ", e.Value))));
        if (message is not null) Assert.Contains(message, messages);
    }

    [Fact]
    public void Rules_FindCyclesAcrossExpressionQueries_AndCountThemAsQueries()
    {
        var cyclic = DashboardJson.Parse(Sample.Replace("$A[\\\"Sum(Price)\\\"] / $B.count", "$D * 2", StringComparison.Ordinal));
        var errors = Assert.Throws<KeelValidationException>(() => DashboardRules.Check(cyclic)).Errors;
        Assert.Equal(["$D refers back to query C (cycle at 0)."], errors["$.elements.w1.queries[2].expression"]);
        Assert.Equal(["$C refers back to query D (cycle at 6)."], errors["$.elements.w1.queries[3].expression"]);

        var queries = string.Join(",", Enumerable.Range(0, 17).Select(i => $"{{\"ref\":\"E{i}\",\"source\":\"expression\",\"expression\":\"{i}\"}}"));
        var json = Sample.Replace("{\"ref\":\"D\",\"source\":\"expression\",\"expression\":\"round($C, 2)\"}", queries, StringComparison.Ordinal);
        Assert.Equal("$.elements.w1.queries", Assert.Throws<CriteriaFormatException>(() => DashboardJson.Parse(json)).Path);
    }

    [Fact]
    public void Rules_TransformationsNeedQueries()
    {
        var json = """
            {"schema":"keel.dashboard/v1","title":"T","time":{"from":"now-1h"},
             "elements":{"m":{"type":"markdown","transformations":[{"kind":"limit","count":5}]}},"layout":{"kind":"grid","sections":[]}}
            """;
        var errors = Assert.Throws<KeelValidationException>(() => DashboardRules.Check(DashboardJson.Parse(json))).Errors;
        Assert.Equal(["Transformations need a widget with queries."], errors["$.elements.m.transformations"]);
        DashboardRules.Check(DashboardJson.Parse(json.Replace("{\"kind\":\"limit\",\"count\":5}", "", StringComparison.Ordinal)));
    }
}
