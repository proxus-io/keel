using Keel.Mcp;
using Keel.Runtime;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using static Keel.AspNetCore.Mcp.McpSchema;
using Endpoints = Keel.AspNetCore.Dashboards.DashboardEndpoints;

namespace Keel.AspNetCore.Mcp;

/// <summary>
/// <c>keel_dashboards</c> (listed when runtime dashboards are active): <c>list</c> the dashboards the caller may see (<c>GET /api/dashboards</c>),
/// <c>get</c> one with its document (<c>GET /api/dashboards/{id}</c>; widgets the caller cannot read are stubs) and, with
/// <see cref="KeelMcpOptions.AllowWrites"/> and not under view-as, <c>create</c> / <c>update</c> (a <c>keel.dashboard/v1</c> document,
/// validated with the caller's permissions; update needs the dashboard's <c>version</c>). Dashboards hold queries, never data.
/// </summary>
internal static class KeelMcpDashboardTools
{
    public const string Name = "keel_dashboards";

    private static readonly RequestDelegate List = Http.KeelHandler.Wrap("dashboards", Endpoints.ListAsync);
    private static readonly RequestDelegate Get = Http.KeelHandler.Wrap("dashboard.get", Endpoints.GetAsync);
    private static readonly RequestDelegate Create = Http.KeelHandler.Wrap("dashboard.create", Endpoints.CreateAsync);
    private static readonly RequestDelegate Update = Http.KeelHandler.Wrap("dashboard.update", Endpoints.UpdateAsync);

    public static void Add(List<McpTool> tools, KeelMcpOptions options, bool writes)
    {
        writes &= options.AllowWrites;
        tools.Add(new(Name, "Dashboards",
            "Runtime dashboards (built by users) and code dashboards you may see: title, folder, tags, sharing. op: list; get (needs 'id': the " +
            "keel.dashboard/v1 document — widgets with their queries; widgets you cannot read are {\"type\"} stubs listed in hiddenElements)" +
            (writes ? "; create (needs 'doc', optional 'sharing' {scope: personal|roles|tenant, roles}); update (needs 'id', 'doc' and the " +
                "dashboard's 'version'). Documents are validated with your permissions." : ".") + KeelMcpTools.Untrusted,
            Object(["op"],
                Enum("op", "list, get" + (writes ? ", create or update." : "."), writes ? ["list", "get", "create", "update"] : ["list", "get"]),
                String("id", "Runtime dashboard id (get, update).", "uuid"),
                AnyObject("doc", "A keel.dashboard/v1 document (create, update)."),
                AnyObject("sharing", "{\"scope\":\"personal|roles|tenant\",\"roles\":[..]} (create, update)."),
                Integer("version", "The dashboard's current version (update).", 1, int.MaxValue)),
            new McpToolAnnotations(ReadOnly: !writes, Destructive: false, Idempotent: !writes)));
    }

    public static Task<RestResult> RunAsync(McpArgs args, KeelMcpOptions options, bool writes,
        Func<RequestDelegate, string, string, RouteValueDictionary, byte[]?, string?, Task<RestResult>> invoke)
    {
        args.Allow("op", "id", "doc", "sharing", "version");
        writes &= options.AllowWrites;
        switch (args.String("op", required: true))
        {
            case "list":
                return invoke(List, HttpMethods.Get, "/api/dashboards", new RouteValueDictionary(), null, null);
            case "get":
            {
                var id = args.Guid("id");
                return invoke(Get, HttpMethods.Get, $"/api/dashboards/{id:D}", new RouteValueDictionary { ["id"] = id.ToString("D") }, null, null);
            }
            case "create" when writes:
                return invoke(Create, HttpMethods.Post, "/api/dashboards", new RouteValueDictionary(), McpArgs.Body(w => args.Copy(w, "doc", "sharing")), null);
            case "update" when writes:
            {
                var id = args.Guid("id");
                var version = args.IfMatch() ?? throw new KeelQueryException("'version' is required.");
                return invoke(Update, HttpMethods.Put, $"/api/dashboards/{id:D}", new RouteValueDictionary { ["id"] = id.ToString("D") },
                    McpArgs.Body(w => args.Copy(w, "doc", "sharing")), version);
            }
            default:
                throw new KeelQueryException("'op' must be list or get" + (writes ? ", create or update." : "."));
        }
    }
}
