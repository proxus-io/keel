using System.Text.Json;

namespace Keel.Tooling.Emit;

/// <summary>Knowledge graph: <c>POST /api/graph/neighbors|expand|path</c> (derived relations, per-hop security).</summary>
public static partial class OpenApiEmitter
{
    private static void GraphPaths(Utf8JsonWriter w)
    {
        const string tag = "Graph";
        foreach (var (op, summary) in new[]
        {
            ("neighbors", "Objects directly related to one object (references, many-to-many links, tree parent / children). Objects the caller cannot read are absent and never traversed; 'truncated' reports neighbors left out by 'limit'."),
            ("expand", "Breadth-first exploration from one object up to 'depth' (1..4) hops within 'maxNodes' (≤500) nodes and 2000 edges; tree relations are walked strictly (a hidden node stops the walk)."),
            ("path", "A shortest path of at most 'maxLength' (1..6) edges between two readable objects over both directions of every allowed relation; 'found' is false when none exists among the objects the caller can read."),
        })
        {
            w.WriteStartObject("/api/graph/" + op);
            w.WriteStartObject("post");
            Operation(w, "graph" + char.ToUpperInvariant(op[0]) + op[1..], summary + " Unknown or unreadable start object ⇒ 404; unknown relation ⇒ 400; 503 on timeout.", tag);
            Body(w, "GraphRequest");
            Responses(w, ("200", "GraphResult", "Nodes, edges (forward direction of each relation) and truncation info."));
            w.WriteEndObject();
            w.WriteEndObject();
        }
    }

    internal static void GraphSchemas(Utf8JsonWriter w)
    {
        Schema(w, "GraphRequest", """{"type":"object","additionalProperties":false,"required":["entity","id"],"properties":{"entity":{"type":"string"},"id":{"type":"string","format":"uuid"},"relations":{"type":["array","null"],"minItems":1,"maxItems":32,"items":{"type":"string"},"description":"Relation end names or relation ids (see 'relations' in /api/meta); omit for all."},"direction":{"enum":["both","out","in"]},"depth":{"type":"integer","minimum":1,"maximum":4,"default":2},"limit":{"type":"integer","minimum":1,"maximum":50,"default":50,"description":"Neighbors per node and relation end."},"maxNodes":{"type":"integer","minimum":1,"maximum":500,"default":500},"toEntity":{"type":"string","description":"path: the end object's entity."},"toId":{"type":"string","format":"uuid","description":"path: the end object."},"maxLength":{"type":"integer","minimum":1,"maximum":6,"default":4},"compact":{"type":"boolean","description":"Short names (e, r) for LLM clients."}}}""");
        Schema(w, "GraphResult", """{"type":"object","required":["nodes","edges","truncated","limitReached"],"properties":{"nodes":{"type":"array","items":{"type":"object","required":["entity","id"],"properties":{"entity":{"type":"string"},"id":{"type":"string","format":"uuid"},"label":{"type":["string","null"]},"depth":{"type":"integer"}}}},"edges":{"type":"array","items":{"type":"object","required":["relation","from","to"],"properties":{"relation":{"type":"string","description":"Relation id {SourceEntityId}.{Name}."},"from":{"type":"string","format":"uuid","description":"Source object."},"to":{"type":"string","format":"uuid","description":"Target object."}}}},"truncated":{"type":"array","items":{"type":"object","properties":{"entity":{"type":"string"},"id":{"type":"string","format":"uuid"},"relation":{"type":"string","description":"End name."},"omitted":{"type":"integer"}}}},"limitReached":{"type":"boolean"},"found":{"type":"boolean","description":"path only."}}}""");
    }
}
