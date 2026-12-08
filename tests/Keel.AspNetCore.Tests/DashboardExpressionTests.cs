using System.Net.Http.Headers;
using System.Text;

namespace Keel.AspNetCore.Tests;

/// <summary>
/// Expression queries and widget transformations over HTTP: stored and returned byte-identical (create, update, versions), a bad
/// expression is a 400 naming the path, the code and the offset, and the batch query endpoint answers an expression query with an
/// <c>invalid</c> error while its hidden operand queries still run.
/// </summary>
public sealed class DashboardExpressionTests(ApiFixture api)
{
    /// <summary>Canonical (the server's member order), so the stored form equals it byte for byte.</summary>
    private static string Doc(string expression = "$A / $B * 100") => $$$"""
        {"schema":"keel.dashboard/v1","title":"Margins","time":{"from":"now-24h"},"elements":{"m":{"type":"table","queries":[
        {"ref":"A","hidden":true,"source":"entity","entity":"{{{Product.EntityId}}}","groupBy":"Name","aggregates":[{"field":"Price","fn":"sum"}]},
        {"ref":"B","hidden":true,"source":"entity","entity":"{{{Product.EntityId}}}","groupBy":"Name","aggregates":[{"field":"Cost","fn":"sum"}]},
        {"ref":"C","source":"expression","expression":"{{{expression}}}","name":{"en":"Margin","tr":"Marj"},"unit":"percent"}],
        "transformations":[{"kind":"calculateField","expression":"if(C > 50, 'high', 'low')","alias":"Band","ref":"C"},
        {"kind":"filterRows","expression":"not (C == null)","disabled":true},
        {"kind":"organize","exclude":["Id"],"rename":{"C":{"en":"Margin %","tr":"Marj %"}},"order":["Name"]},
        {"kind":"sortBy","field":"C","desc":true,"ref":"C"},{"kind":"limit","count":5},
        {"kind":"groupBy","by":["Band"],"aggregates":[{"field":"C","fn":"avg"}],"ref":"C"},{"kind":"join","on":"Name","mode":"outer"},
        {"kind":"reduce","calcs":["last","max"]},{"kind":"pivot","row":"Name","column":"Band","value":"C"}]}},
        "layout":{"kind":"grid","sections":[{"id":"main","items":[{"element":"m","x":0,"y":0,"w":24,"h":8}]}]}}
        """.Replace("\n", "", StringComparison.Ordinal);

    private static async Task<HttpResponseMessage> Send(HttpClient client, HttpMethod method, string url, string json, long? ifMatch = null)
    {
        var request = new HttpRequestMessage(method, url) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        if (ifMatch is { } v) request.Headers.IfMatch.Add(new EntityTagHeaderValue("\"" + v + "\""));
        return await client.SendAsync(request);
    }

    [Fact]
    public async Task ExpressionQueries_AndTransformations_RoundTripExactly()
    {
        var t = new Tenant(api);
        var created = await (await Send(t.Manager, HttpMethod.Post, "/api/dashboards", "{\"doc\":" + Doc() + "}")).Json(HttpStatusCode.Created);
        Assert.Equal(Doc(), created.GetProperty("doc").Canonical());
        var id = created.GetProperty("id").GetGuid();

        var updated = Doc("round(avg($A) / avg($B), 2)");
        await (await Send(t.Manager, HttpMethod.Put, $"/api/dashboards/{id}", "{\"doc\":" + updated + "}", ifMatch: 1)).Json();
        Assert.Equal(updated, (await (await t.Manager.GetAsync($"/api/dashboards/{id}")).Json()).GetProperty("doc").Canonical());
        Assert.Equal(Doc(), (await (await t.Manager.GetAsync($"/api/dashboards/{id}/versions/1")).Json()).GetProperty("doc").Canonical());

        // What the client got back saves unchanged (no drift on a second round trip).
        await (await Send(t.Manager, HttpMethod.Put, $"/api/dashboards/{id}", "{\"doc\":" + updated + "}", ifMatch: 2)).Json();
        Assert.Equal(updated, (await (await t.Manager.GetAsync($"/api/dashboards/{id}")).Json()).GetProperty("doc").Canonical());
    }

    [Fact]
    public async Task BadExpressions_AreRejected_WithPathCodeAndOffset()
    {
        var t = new Tenant(api);
        var syntax = await (await Send(t.Manager, HttpMethod.Post, "/api/dashboards", "{\"doc\":" + Doc("$A / $B * ") + "}")).Json(HttpStatusCode.BadRequest);
        var errors = syntax.GetProperty("errors");
        Assert.Equal("Unexpected end of the expression (syntax at 10).", errors.GetProperty("$.elements.m.queries[2].expression")[0].GetString());

        var cyclic = await (await Send(t.Manager, HttpMethod.Post, "/api/dashboards", "{\"doc\":" + Doc("$A + $C") + "}")).Json(HttpStatusCode.BadRequest);
        Assert.Equal("Query C cannot reference itself (cycle at 5).", cyclic.GetProperty("errors").GetProperty("$.elements.m.queries[2].expression")[0].GetString());

        var row = Doc().Replace("if(C > 50, 'high', 'low')", "$A * 2", StringComparison.Ordinal);
        var refInRow = await (await Send(t.Manager, HttpMethod.Post, "/api/dashboards", "{\"doc\":" + row + "}")).Json(HttpStatusCode.BadRequest);
        Assert.Contains("(refInRow at 0)", refInRow.GetProperty("errors").GetProperty("$.elements.m.transformations[0].expression")[0].GetString(),
            StringComparison.Ordinal);

        var strict = Doc().Replace("{\"kind\":\"limit\",\"count\":5}", "{\"kind\":\"limit\",\"count\":5,\"field\":\"x\"}", StringComparison.Ordinal);
        Assert.Contains("$.doc.elements.m.transformations[4]",
            await (await Send(t.Manager, HttpMethod.Post, "/api/dashboards", "{\"doc\":" + strict + "}")).Problem(HttpStatusCode.BadRequest), StringComparison.Ordinal);
    }

    [Fact]
    public async Task QueryEndpoint_AnswersExpressionQueriesWithInvalid_AndRunsTheHiddenOperands()
    {
        var t = new Tenant(api);
        var body = $$$"""
            {"time":{"from":"now-1h","zone":"utc"},"queries":[
             {"widget":"m","query":{"ref":"A","hidden":true,"source":"entity","entity":"{{{Product.EntityId}}}","aggregates":[{"fn":"count"}]}},
             {"widget":"m","query":{"ref":"C","source":"expression","expression":"$A * 2"}}]}
            """;
        var results = (await (await t.Manager.PostJson("/api/dashboards/query", body)).Json()).GetProperty("results").EnumerateArray().ToList();
        Assert.Equal(("A", "ok"), (results[0].GetProperty("ref").GetString(), results[0].GetProperty("status").GetString()));
        Assert.Equal(("C", "error", "invalid"),
            (results[1].GetProperty("ref").GetString(), results[1].GetProperty("status").GetString(), results[1].GetProperty("code").GetString()));
        Assert.Equal("Expression queries are evaluated in the browser; send their operand queries instead.", results[1].GetProperty("message").GetString());
    }
}

internal static class CanonicalJson
{
    /// <summary>The element re-encoded without HTML-safe escapes (the HTTP writer escapes ' and &gt; as \u0027 / \u003E; same JSON value).</summary>
    public static string Canonical(this JsonElement e)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var w = new System.Text.Json.Utf8JsonWriter(buffer, new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            e.WriteTo(w);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
