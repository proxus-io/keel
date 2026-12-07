using System.Text.Json;
using Keel.Metadata;

namespace Keel.Tooling.Emit;

/// <summary>Trend series per telemetry entity (<c>POST /api/telemetry/{entityId}/series</c>).</summary>
public static partial class OpenApiEmitter
{
    private static void SeriesPath(Utf8JsonWriter w, EntityDescriptor e, string tag)
    {
        w.WriteStartObject($"/api/telemetry/{e.Id}/series");
        w.WriteStartObject("post");
        Operation(w, "series" + Id(e), $"Time-bucketed aggregates of {e.Caption} for trend charts: buckets aligned in the given time zone, " +
            "empty buckets as gaps (count 0, null values), an optional split into the top keys plus 'others'. The caller's read predicate " +
            "restricts the rows before bucketing; unreadable members cannot be aggregated or split by.", tag);
        Body(w, "SeriesRequest");
        Responses(w, ("200", "SeriesResult", "One value per bucket and series."),
            ("503", "ProblemDetails", "Keel:Database:StatementTimeout exceeded (code timeout)."));
        w.WriteEndObject();
        w.WriteEndObject();
    }

    internal static void SeriesSchemas(Utf8JsonWriter w)
    {
        Schema(w, "SeriesRequest", """{"type":"object","additionalProperties":false,"required":["from","to","series"],"properties":{"from":{"type":"string","format":"date-time"},"to":{"type":"string","format":"date-time"},"bucket":{"type":"string","enum":["auto","1s","5s","10s","15s","30s","1m","5m","10m","15m","30m","1h","2h","3h","6h","12h","1d","1w","1mo","productionDay","shift"],"default":"auto","description":"2h-12h are aligned to the local wall clock, 1d / 1w / 1mo are calendar buckets in timeZone; productionDay / shift (entities with a business zone) follow the work calendar."},"points":{"type":"integer","minimum":2,"maximum":5000,"default":300,"description":"Target bucket count of 'auto'."},"series":{"type":"array","minItems":1,"maxItems":12,"items":{"type":"object","additionalProperties":false,"required":["field","fn"],"properties":{"field":{"type":"string"},"fn":{"type":"string","enum":["avg","min","max","sum","count","last"]}}}},"splitBy":{"type":["string","null"]},"top":{"type":"integer","minimum":1,"maximum":20,"default":8},"filter":{"description":"Criteria (same as /query)."},"timeZone":{"type":["string","null"],"description":"IANA zone the buckets are aligned to (default: the caller's viewer zone, meta timeZone)."},"weekStart":{"type":["string","null"],"enum":["mon","sun","sat",null],"description":"First day of 1w buckets (default: the caller's)."},"zoneMode":{"type":["string","null"],"enum":["business","viewer","tenant","utc",null],"description":"Zone of the buckets when timeZone is not pinned: business = the object's site zone (object series) or per site from the stored production date and shift (telemetry productionDay / shift buckets)."}}}""");
        Schema(w, "SeriesResult", """{"type":"object","required":["bucket","bucketMs","calendar","timeZone","from","to","times","splitBy","truncated","series"],"properties":{"bucket":{"type":"string"},"bucketMs":{"type":"integer"},"calendar":{"type":"boolean","description":"Local calendar days (23-25 h across DST)."},"timeZone":{"type":["string","null"],"description":"Null: per-site buckets (use dates / shifts as labels)."},"zoneMode":{"type":"string"},"dates":{"type":"array","items":{"type":"string","format":"date"}},"shifts":{"type":"array","items":{"type":"string"}},"from":{"type":"string","format":"date-time"},"to":{"type":"string","format":"date-time"},"times":{"type":"array","items":{"type":"integer","description":"Bucket start, Unix milliseconds."}},"splitBy":{"type":["string","null"]},"truncated":{"type":"boolean"},"series":{"type":"array","items":{"type":"object","required":["count","values"],"properties":{"key":{},"other":{"type":"boolean"},"count":{"type":"array","items":{"type":"integer"}},"values":{"type":"object","additionalProperties":{"type":"array","items":{"type":["number","null"]}}}}}}}}""");
    }
}
