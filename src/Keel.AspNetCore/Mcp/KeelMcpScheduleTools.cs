using Keel.Mcp;
using Keel.Runtime;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using static Keel.AspNetCore.Mcp.McpSchema;

namespace Keel.AspNetCore.Mcp;

/// <summary>
/// <c>keel_schedules</c> (listed when schedules are active and the caller is not viewing as another role): <c>list</c> the caller's
/// scheduled reports and subscriptions (<c>GET /api/schedules</c>) and, with <see cref="KeelMcpOptions.AllowWrites"/>, <c>run</c> one now
/// (<c>POST /api/schedules/{id}/run</c>: runs as the schedule's owner with the owner's current permissions; the result goes to the
/// notification center and e-mail, never into the tool answer).
/// </summary>
internal static class KeelMcpScheduleTools
{
    public const string Name = "keel_schedules";

    private static readonly RequestDelegate List = Http.KeelHandler.Wrap("schedules", Schedules.ScheduleEndpoints.ListAsync);
    private static readonly RequestDelegate Run = Http.KeelHandler.Wrap("schedule.run", Schedules.ScheduleEndpoints.RunAsync);

    public static void Add(List<McpTool> tools, KeelMcpOptions options) =>
        tools.Add(new(Name, "Scheduled reports and subscriptions",
            "Your scheduled reports (exports, dashboard key figures, alarm digests) and subscriptions (alarms, object-set entries, status " +
            "changes) with their recurrence, zone, next and last run. op: list" + (options.AllowWrites ? "; run (needs 'id': runs it now as its owner " +
            "and delivers to the notification center / e-mail; answers only the status)." : ".") + KeelMcpTools.Untrusted,
            Object(["op"],
                Enum("op", "list or run.", options.AllowWrites ? ["list", "run"] : ["list"]),
                String("id", "Schedule id (run).", "uuid")),
            new McpToolAnnotations(ReadOnly: !options.AllowWrites, Destructive: false, Idempotent: false)));

    public static Task<RestResult> RunAsync(McpArgs args, KeelMcpOptions options,
        Func<RequestDelegate, string, string, RouteValueDictionary, Task<RestResult>> invoke)
    {
        args.Allow("op", "id");
        return args.String("op", required: true) switch
        {
            "list" => invoke(List, HttpMethods.Get, "/api/schedules", new RouteValueDictionary()),
            "run" when options.AllowWrites => RunOne(args, invoke),
            _ => throw new KeelQueryException("'op' must be list" + (options.AllowWrites ? " or run." : ".")),
        };
    }

    private static Task<RestResult> RunOne(McpArgs args, Func<RequestDelegate, string, string, RouteValueDictionary, Task<RestResult>> invoke)
    {
        var id = args.Guid("id");
        return invoke(Run, HttpMethods.Post, $"/api/schedules/{id:D}/run", new RouteValueDictionary { ["id"] = id.ToString("D") });
    }
}
