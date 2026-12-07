using Keel.Mcp;
using Keel.Runtime;
using Keel.Runtime.Graph;
using Microsoft.AspNetCore.Http;
using static Keel.AspNetCore.Mcp.McpSchema;

namespace Keel.AspNetCore.Mcp;

/// <summary>
/// The graph tools (listed only when the caller may traverse some relation): <c>keel_neighbors</c>, <c>keel_expand</c>, <c>keel_path</c>.
/// They run the REST graph endpoints in process (same per-hop security) with compact results (<c>{e,id,label}</c> nodes, <c>{r,from,to}</c>
/// edges) and small default limits so a result stays well inside <see cref="KeelMcpOptions.MaxResponseBytes"/>.
/// </summary>
internal static class KeelMcpGraphTools
{
    public const int DefaultMaxNodes = 50, MaxNodes = 200, DefaultLimit = 20;

    private const string Shape =
        " Answer: {nodes:[{e (entity id),id,label}],edges:[{r (relation id),from (source id),to (target id)}],truncated:[{id,r,omitted}]," +
        "limitReached}; objects you cannot read are absent and never traversed. Relation names: see 'relations' in keel_describe.";

    public static void Add(List<McpTool> tools, KeelMcpScope scope)
    {
        var annotations = new McpToolAnnotations(ReadOnly: true, Destructive: false, Idempotent: true);
        tools.Add(new(KeelMcpTools.Neighbors, "Related objects",
            "Lists the objects directly related to one object (references, links, tree parent / children), optionally only some relations " +
            "or one direction." + Shape + KeelMcpTools.Untrusted,
            Object(["entity", "id"],
                Enum("entity", "Entity id of the object.", scope.Graph),
                String("id", "Object id.", "uuid"),
                Array("relations", "Relation end names (or relation ids) to follow; omit for all.", StringItem, Http.GraphRequest.MaxRelations),
                Enum("direction", "out: relations this object is the source of; in: the inverse ends; both (default).", ["both", "out", "in"]),
                Integer("limit", "Neighbors per relation.", 1, GraphLimits.HardFanOut, DefaultLimit)),
            annotations));
        tools.Add(new(KeelMcpTools.Expand, "Explore the neighborhood",
            "Breadth-first exploration from one object up to 'depth' hops (e.g. the machines, documents and alarms around a production line)." +
            Shape + KeelMcpTools.Untrusted,
            Object(["entity", "id"],
                Enum("entity", "Entity id of the start object.", scope.Graph),
                String("id", "Start object id.", "uuid"),
                Integer("depth", "Hops.", 1, GraphLimits.HardMaxDepth, 2),
                Array("relations", "Relation end names (or relation ids) to follow; omit for all.", StringItem, Http.GraphRequest.MaxRelations),
                Integer("maxNodes", "Node budget.", 1, MaxNodes, DefaultMaxNodes),
                Integer("limit", "Neighbors per node and relation.", 1, GraphLimits.HardFanOut, DefaultLimit)),
            annotations));
        tools.Add(new(KeelMcpTools.Path, "How are two objects connected",
            "Finds a shortest chain of relations between two objects (both directions of every relation). 'found' is false when none " +
            "exists within maxLength among the objects you can read." + Shape + KeelMcpTools.Untrusted,
            Object(["entity", "id", "toEntity", "toId"],
                Enum("entity", "Entity id of the start object.", scope.Graph),
                String("id", "Start object id.", "uuid"),
                Enum("toEntity", "Entity id of the end object.", scope.Graph),
                String("toId", "End object id.", "uuid"),
                Integer("maxLength", "Maximum number of edges.", 1, GraphLimits.HardMaxPathLength, 4),
                Array("relations", "Relation end names (or relation ids) to follow; omit for all.", StringItem, Http.GraphRequest.MaxRelations)),
            annotations));
    }

    /// <summary>Validates the arguments (names, entity ids in scope, GUIDs) and forwards them to the REST endpoint with <c>"compact":true</c>.</summary>
    public static Task<RestResult> RunAsync(string tool, McpArgs args, KeelMcpScope scope, Func<RequestDelegate, string, byte[], Task<RestResult>> invoke)
    {
        string[] names = tool switch
        {
            KeelMcpTools.Neighbors => ["entity", "id", "relations", "direction", "limit"],
            KeelMcpTools.Expand => ["entity", "id", "depth", "relations", "maxNodes", "limit"],
            _ => ["entity", "id", "toEntity", "toId", "maxLength", "relations"],
        };
        args.Allow(names);
        var entity = InScope(args.String("entity", required: true)!, scope);
        var id = args.Guid("id");
        string? toEntity = null;
        Guid toId = default;
        if (tool == KeelMcpTools.Path)
        {
            toEntity = InScope(args.String("toEntity", required: true)!, scope);
            toId = args.Guid("toId");
        }
        var limit = tool == KeelMcpTools.Path ? (int?)null : args.Integer("limit", 1, GraphLimits.HardFanOut) ?? DefaultLimit;
        var maxNodes = tool == KeelMcpTools.Expand ? args.Integer("maxNodes", 1, MaxNodes) ?? DefaultMaxNodes : (int?)null;
        var body = McpArgs.Body(w =>
        {
            w.WriteString("entity", entity);
            w.WriteString("id", id);
            if (toEntity is not null)
            {
                w.WriteString("toEntity", toEntity);
                w.WriteString("toId", toId);
            }
            args.Copy(w, "relations", "direction", "depth", "maxLength");
            if (limit is { } l) w.WriteNumber("limit", l);
            if (maxNodes is { } n) w.WriteNumber("maxNodes", n);
            w.WriteBoolean("compact", true);
        });
        var (handler, path) = tool switch
        {
            KeelMcpTools.Neighbors => (McpRestBridge.Neighbors, "/api/graph/neighbors"),
            KeelMcpTools.Expand => (McpRestBridge.Expand, "/api/graph/expand"),
            _ => (McpRestBridge.Path, "/api/graph/path"),
        };
        return invoke(handler, path, body);
    }

    private static string InScope(string entity, KeelMcpScope scope) =>
        scope.Graph.Contains(entity) ? entity : throw new KeelNotFoundException("Unknown entity.");
}
