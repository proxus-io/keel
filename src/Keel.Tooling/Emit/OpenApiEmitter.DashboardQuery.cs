using System.Text.Json;

namespace Keel.Tooling.Emit;

/// <summary>Runtime dashboards: <c>POST /api/dashboards/query</c> (widget queries as the viewer).</summary>
public static partial class OpenApiEmitter
{
    private static void DashboardQueryPaths(Utf8JsonWriter w)
    {
        w.WriteStartObject("/api/dashboards/query");
        w.WriteStartObject("post");
        Operation(w, "dashboardsQuery",
            "Runs up to 64 widget queries AS THE CALLER through the regular query APIs (entity rows / groups / totals with compare, telemetry " +
            "series, latest values, object series, alarms) and answers column frames. The time is resolved server-side (now-15m, today, " +
            "thisShift, productionDay, ISO) in the anchor zone; variables ({\"param\":\"x\"} criteria nodes, ids) are substituted and object ids " +
            "the caller cannot read are dropped. Each query has its own status: ok, forbidden (no detail: unknown, denied and unreadable look " +
            "the same) or error (code and message of the regular API); one failing query never fails the batch.", "Dashboards");
        Body(w, "DashboardQueryRequest");
        Responses(w, ("200", "DashboardQueryResponse", "One result per query, in request order."));
        w.WriteEndObject();
        w.WriteEndObject();
    }

    internal static void DashboardQuerySchemas(Utf8JsonWriter w)
    {
        const string time = """{"type":"object","additionalProperties":false,"required":["from"],"properties":{"from":{"type":"string","maxLength":64,"description":"now, now-15m (s m h d w M y), a period token (today, yesterday, thisWeek, lastWeek, thisMonth, lastMonth, thisQuarter, lastQuarter, thisYear, lastYear, thisShift, lastShift, productionDay, lastProductionDay) or an ISO instant / local date."},"to":{"type":["string","null"],"maxLength":64},"zone":{"type":["string","null"],"maxLength":64,"description":"business (default) | viewer | tenant | utc | an IANA zone."}}}""";
        Schema(w, "DashboardTime", time);
        Schema(w, "DashboardWidgetQuery", """{"type":"object","required":["ref","source"],"properties":{"ref":{"type":"string","maxLength":64},"hidden":{"type":"boolean"},"source":{"enum":["entity","telemetry","latest","objectSeries","alarms"]},"entity":{"type":"string"},"filter":{"description":"Criteria; a comparison may take {\"param\":\"variable\"} instead of a value."},"timeField":{"type":"string"},"groupBy":{"type":"string"},"aggregates":{"type":"array","maxItems":32,"items":{"type":"object","required":["fn"],"properties":{"field":{"type":"string"},"fn":{"enum":["count","sum","avg","min","max"]}}}},"select":{"type":"array","maxItems":256,"items":{"type":"string"}},"sort":{"type":"array","maxItems":16,"items":{"type":"object","required":["field"],"properties":{"field":{"type":"string"},"desc":{"type":"boolean"}}}},"take":{"type":"integer","minimum":1,"maximum":1000},"compare":{"type":"boolean"},"series":{"type":"array","maxItems":12,"items":{}},"splitBy":{"type":"string"},"top":{"type":"integer","minimum":1,"maximum":20},"bucket":{"type":"string","description":"auto, a width (1m, 1h, 1d...), productionDay or shift."},"live":{"type":"object","properties":{"mode":{"enum":["last","window"]},"maxHz":{"type":"number"}}},"ids":{"oneOf":[{"type":"array","maxItems":200,"items":{"type":"string","format":"uuid"}},{"type":"object","required":["param"],"properties":{"param":{"type":"string"}}}]},"id":{"oneOf":[{"type":"string","format":"uuid"},{"type":"object","required":["param"],"properties":{"param":{"type":"string"}}}]},"within":{"enum":["15m","1h","24h","7d","30d"]},"state":{"enum":["active","unacknowledged","all"]},"minSeverity":{"enum":["info","warning","critical"]}}}""");
        Schema(w, "DashboardQueryRequest", """{"type":"object","additionalProperties":false,"required":["time","queries"],"properties":{"time":{"$ref":"#/components/schemas/DashboardTime"},"variables":{"type":"object","maxProperties":64,"additionalProperties":{"type":"array","maxItems":200,"items":{"type":"string","maxLength":256}},"description":"Values per variable; [\"$__all\"] = all (no restriction); 'this' is the context object."},"context":{"type":["object","null"],"required":["entity","id"],"properties":{"entity":{"type":"string"},"id":{"type":"string","format":"uuid"}}},"queries":{"type":"array","maxItems":64,"items":{"type":"object","additionalProperties":false,"required":["widget","query"],"properties":{"widget":{"type":"string","maxLength":64},"width":{"type":["integer","null"],"minimum":1,"description":"Target point count of automatic buckets (capped at 5000)."},"query":{"$ref":"#/components/schemas/DashboardWidgetQuery"},"time":{"oneOf":[{"$ref":"#/components/schemas/DashboardTime"},{"type":"null"}]}}}}}}""");
        Schema(w, "DashboardFrame", """{"type":"object","required":["fields"],"properties":{"fields":{"type":"array","items":{"type":"object","required":["name","type","values"],"properties":{"name":{"type":"string"},"type":{"enum":["time","number","string","boolean","id"]},"caption":{"type":"string"},"entity":{"type":"string"},"member":{"type":"string"},"series":{"type":"string"},"unit":{"type":"string"},"values":{"type":"array","items":{"type":["number","string","boolean","null"]}}}}},"previous":{"type":"object","additionalProperties":{"type":["number","null"]}},"live":{"type":"string"}}}""");
        Schema(w, "DashboardQueryResponse", """{"type":"object","required":["time","results"],"properties":{"time":{"type":"object","required":["from","to","zone"],"properties":{"from":{"type":"string","format":"date-time"},"to":{"type":"string","format":"date-time"},"zone":{"type":"string"}}},"results":{"type":"array","items":{"type":"object","required":["widget","ref","status"],"properties":{"widget":{"type":"string"},"ref":{"type":"string"},"status":{"enum":["ok","forbidden","error"]},"frame":{"$ref":"#/components/schemas/DashboardFrame"},"truncated":{"type":"boolean"},"code":{"type":"string"},"message":{"type":"string"}}}}}}""");
    }
}
