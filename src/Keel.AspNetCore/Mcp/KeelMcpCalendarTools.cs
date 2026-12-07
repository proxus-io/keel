using Keel.Mcp;
using Keel.Runtime;
using Microsoft.AspNetCore.Http;
using static Keel.AspNetCore.Mcp.McpSchema;

namespace Keel.AspNetCore.Mcp;

/// <summary>
/// <c>keel_calendar</c> (listed when the caller may read some entity with a business zone): business time of one object (its site zone,
/// work calendar, production day and shifts), run through <c>POST /api/data/{entity}/{id}/business-time</c> in process (same object
/// security; an unreadable site falls back to the organization zone).
/// </summary>
internal static class KeelMcpCalendarTools
{
    public const string Name = "keel_calendar";

    public static void Add(List<McpTool> tools, KeelMcpScope scope) =>
        tools.Add(new(Name, "Business time of an object",
            "Site time zone, work calendar, production day and shifts of an object with a business zone (a machine, line or site). " +
            "op: now (summary at 'at'), productionDate (production day containing 'at'), shiftAt (shift running at 'at'), shiftsBetween " +
            "('from'..'to', at most 62 days), isWorkingDay ('date', yyyy-MM-dd). Answer: {timeZone,zoneSource:object|tenant,calendar,..}; " +
            "times are UTC ISO 8601, 'local' is wall time at the site." + KeelMcpTools.Untrusted,
            Object(["entity", "id", "op"],
                Enum("entity", "Entity id of the object.", scope.BusinessTime),
                String("id", "Object id.", "uuid"),
                Enum("op", "Question to answer.", ["now", "productionDate", "shiftAt", "shiftsBetween", "isWorkingDay"]),
                String("at", "Instant (ISO 8601); default now.", "date-time"),
                String("from", "Start of shiftsBetween (ISO 8601).", "date-time"),
                String("to", "End of shiftsBetween (ISO 8601).", "date-time"),
                String("date", "Production date of isWorkingDay (yyyy-MM-dd).", "date")),
            new McpToolAnnotations(ReadOnly: true, Destructive: false, Idempotent: true)));

    /// <summary>Validates the arguments and forwards <c>{op,at,from,to,date}</c> to the REST endpoint.</summary>
    public static Task<RestResult> RunAsync(McpArgs args, KeelMcpScope scope, Func<RequestDelegate, string, string, Guid, byte[], Task<RestResult>> invoke)
    {
        args.Allow("entity", "id", "op", "at", "from", "to", "date");
        var entityId = args.String("entity", required: true)!;
        if (!scope.BusinessTime.Contains(entityId)) throw new KeelNotFoundException("Unknown entity.");
        var id = args.Guid("id");
        var body = McpArgs.Body(w => args.Copy(w, "op", "at", "from", "to", "date"));
        return invoke(McpRestBridge.BusinessTime, entityId, $"/api/data/{entityId}/{id:D}/business-time", id, body);
    }
}
