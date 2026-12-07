using System.Text.Json;
using Keel.AspNetCore.Http;
using Keel.Mcp;
using Keel.Runtime;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using static Keel.AspNetCore.Mcp.McpSchema;

namespace Keel.AspNetCore.Mcp;

/// <summary>
/// The object-set tools (listed when the caller may read some entity): <c>keel_object_sets</c> (the named sets the caller may see and
/// evaluate, compact) and <c>keel_object_set</c> (the rows of one set, keyset-paged); with <see cref="KeelMcpOptions.AllowWrites"/> also
/// <c>keel_create_object_set</c> (a personal or — with the organization-settings capability — shared set). They run the REST endpoints in
/// process: every set is evaluated with the caller's permissions, never its creator's.
/// </summary>
internal static class KeelMcpObjectSetTools
{
    public const string List = "keel_object_sets", Rows = "keel_object_set", Create = "keel_create_object_set";
    public const int MaxListed = 100;

    private static readonly RequestDelegate ListHandler = KeelHandler.Wrap("objectSets", ObjectSetEndpoints.ListAsync);
    private static readonly RequestDelegate RowsHandler = KeelHandler.Wrap("objectSet.rows", ObjectSetEndpoints.RowsAsync);
    private static readonly RequestDelegate CreateHandler = KeelHandler.Wrap("objectSet.create", ObjectSetEndpoints.CreateAsync);

    public static bool Has(string name) => name is List or Rows or Create;

    public static void Add(List<McpTool> tools, KeelMcpScope scope, KeelMcpOptions options)
    {
        var read = new McpToolAnnotations(ReadOnly: true, Destructive: false, Idempotent: true);
        tools.Add(new(List, "List object sets",
            "Lists the named object sets you may use: saved, shared or built-in definitions such as \"critical welders\" (entity + criteria + " +
            "optional traversal along relations). Answer: {sets:[{name,caption,entity (entity of the set's objects),from (entity the criteria " +
            "applies to),scope (code|tenant|user),criteria,traverse}],truncated}. Use a set with keel_object_set, or as {\"inSet\":\"<name>\"} " +
            "in any keel_query / keel_aggregate filter. Sets are evaluated with your permissions." + KeelMcpTools.Untrusted,
            Object([], Enum("entity", "Only sets yielding objects of this entity.", scope.Objects)),
            read));
        tools.Add(new(Rows, "Rows of an object set",
            $"Reads the objects of one named object set (at most {options.MaxRows} rows per call; pass 'next' as 'after' for the next page), " +
            "optionally narrowed by a filter, with select and sort like keel_query. Only objects you may read are returned." + KeelMcpTools.Untrusted,
            Object(["name"],
                String("name", "Object set name (see keel_object_sets).", maxLength: Keel.Criteria.InSetNode.MaxNameLength),
                AnyObject("filter", "Extra criteria JSON on the set's entity (ANDed)."),
                Array("sort", "Sort order; default: the set's sort.", ObjectItem(["field"], ("field", "string"), ("desc", "boolean")), 8),
                Array("select", "Members or one-hop reference paths to return.", StringItem, 64),
                Integer("take", "Rows to return.", 1, options.MaxRows, Math.Min(50, options.MaxRows)),
                String("after", "Cursor of the previous page ('next').")),
            read));
        if (options.AllowWrites)
            tools.Add(new(Create, "Create an object set",
                "Saves a named object set: 'entity' + 'criteria' (Keel criteria JSON) + optional 'traverse' (up to 2 relation end names, see " +
                "keel_describe) + 'sort'. 'scope' user (default, only you) or tenant (shared; needs the organization-settings permission). " +
                "Validated with your permissions; audited." + KeelMcpTools.Untrusted,
                Object(["name", "caption", "entity"],
                    String("name", "Unique name: a letter, then letters, digits, '_', '.', '-'.", maxLength: Keel.Criteria.InSetNode.MaxNameLength),
                    String("caption", "Display caption.", maxLength: Runtime.ObjectSets.ObjectSetRules.MaxCaptionLength),
                    Enum("entity", "Entity the criteria applies to.", scope.Objects),
                    Enum("scope", "user (default) or tenant.", ["user", "tenant"]),
                    AnyObject("criteria", "Criteria JSON on 'entity'."),
                    Array("traverse", "Relation steps, e.g. [{\"relation\":\"documentedBy\"}].", ObjectItem(["relation"], ("relation", "string")),
                        Runtime.ObjectSets.ObjectSetRules.MaxSteps),
                    Array("sort", "Default sort of the final entity.", ObjectItem(["field"], ("field", "string"), ("desc", "boolean")), 4)),
                new McpToolAnnotations(ReadOnly: false, Destructive: false, Idempotent: false)));
    }

    public static async Task<RestResult> RunAsync(string tool, McpArgs args, KeelMcpScope scope, int maxRows,
        Func<RequestDelegate, string, string, RouteValueDictionary, byte[]?, Task<RestResult>> invoke)
    {
        switch (tool)
        {
            case List:
            {
                args.Allow("entity");
                var entity = args.String("entity", required: false);
                if (entity is not null && !scope.Objects.Contains(entity)) throw new KeelNotFoundException("Unknown entity.");
                var path = "/api/object-sets" + (entity is null ? "" : "?entity=" + Uri.EscapeDataString(entity));
                var result = await invoke(ListHandler, HttpMethods.Get, path, new RouteValueDictionary(), null);
                return result.IsSuccess ? result with { Body = Compact(result.Body) } : result;
            }
            case Rows:
            {
                args.Allow("name", "filter", "sort", "select", "take", "after");
                var name = args.String("name", required: true)!;
                if (Runtime.ObjectSets.ObjectSetRules.NameError(name) is not null) throw new KeelNotFoundException("Unknown or inaccessible object set.");
                var take = args.Take(maxRows);
                var body = McpArgs.Body(w =>
                {
                    args.Copy(w, "filter", "sort", "select", "after");
                    w.WriteNumber("take", take);
                });
                return await invoke(RowsHandler, HttpMethods.Post, $"/api/object-sets/{Uri.EscapeDataString(name)}/rows",
                    new RouteValueDictionary { ["name"] = name }, body);
            }
            default:
            {
                args.Allow("name", "caption", "entity", "scope", "criteria", "traverse", "sort");
                var entity = args.String("entity", required: true)!;
                if (!scope.Objects.Contains(entity)) throw new KeelNotFoundException("Unknown entity.");
                var body = McpArgs.Body(w => args.Copy(w, "name", "caption", "entity", "scope", "criteria", "traverse", "sort"));
                return await invoke(CreateHandler, HttpMethods.Post, "/api/object-sets", new RouteValueDictionary(), body);
            }
        }
    }

    /// <summary><c>{sets:[{name,caption,entity,from,scope,criteria,traverse}],truncated}</c> from the REST list (at most <see cref="MaxListed"/>).</summary>
    private static byte[] Compact(byte[] body)
    {
        using var document = JsonDocument.Parse(body);
        var sets = document.RootElement.GetProperty("sets");
        return McpArgs.Body(w =>
        {
            w.WriteStartArray("sets");
            var count = 0;
            foreach (var s in sets.EnumerateArray())
            {
                if (count++ == MaxListed) break;
                w.WriteStartObject();
                w.WriteString("name", s.GetProperty("name").GetString());
                w.WriteString("caption", s.GetProperty("caption").GetString());
                w.WriteString("entity", s.GetProperty("targetEntity").GetString());
                w.WriteString("from", s.GetProperty("entity").GetString());
                w.WriteString("scope", s.GetProperty("scope").GetString());
                w.WritePropertyName("criteria");
                s.GetProperty("criteria").WriteTo(w);
                w.WritePropertyName("traverse");
                s.GetProperty("traverse").WriteTo(w);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteBoolean("truncated", sets.GetArrayLength() > MaxListed);
        });
    }
}
