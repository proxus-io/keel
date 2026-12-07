using System.Text.Json;
using Keel.Metadata;

namespace Keel.Tooling.Emit;

/// <summary>Time-series properties: <c>POST /api/data/{entityId}/{id}/series/query</c> per entity with series, <c>POST /api/series/latest</c>.</summary>
public static partial class OpenApiEmitter
{
    private static void TimeSeriesPaths(Utf8JsonWriter w, ModelRegistry registry)
    {
        const string tag = "Series";
        var any = false;
        foreach (var e in registry.Entities.Where(e => e.Kind == EntityKind.Entity && e.Series.Count > 0))
        {
            any = true;
            w.WriteStartObject($"/api/data/{e.Id}/{{id}}/series/query");
            w.WriteStartArray("parameters");
            Parameter(w, "id", "path", "string", required: true, format: "uuid");
            w.WriteEndArray();
            w.WriteStartObject("post");
            Operation(w, "series" + Id(e) + "Object", $"Bucketed time series of one {e.Caption} ({string.Join(", ", e.Series.Select(s => s.Name))}): " +
                "'series[].field' names a series; no splitBy / filter. The object must be readable (404), every series readable (unknown and " +
                "denied are the same 400); readings are filtered by the source telemetry's read predicate.", tag);
            Body(w, "SeriesRequest");
            Responses(w, ("200", "ObjectSeriesResult", "One value per bucket and series (labels 'Avg(Temperature)')."),
                ("503", "ProblemDetails", "Statement timeout exceeded (code timeout)."));
            w.WriteEndObject();
            w.WriteEndObject();
        }
        if (!any) return;
        w.WriteStartObject("/api/series/latest");
        w.WriteStartObject("post");
        Operation(w, "seriesLatest", "The newest reading per object and bound series within 'within'; unreadable or missing ids are absent.", tag);
        Body(w, "LatestSeriesRequest");
        Responses(w, ("200", "LatestSeriesResult", "One item per readable id."));
        w.WriteEndObject();
        w.WriteEndObject();
    }

    internal static void TimeSeriesSchemas(Utf8JsonWriter w)
    {
        Schema(w, "ObjectSeriesResult", """{"allOf":[{"$ref":"#/components/schemas/SeriesResult"},{"type":"object","properties":{"rollups":{"type":"array","items":{"type":"object","properties":{"relation":{"type":"string"},"objects":{"type":"integer"},"truncated":{"type":"boolean"}}}}}}]}""");
        Schema(w, "LatestSeriesRequest", """{"type":"object","additionalProperties":false,"required":["entity","ids"],"properties":{"entity":{"type":"string"},"ids":{"type":"array","maxItems":200,"items":{"type":"string","format":"uuid"}},"series":{"type":["array","null"],"maxItems":12,"items":{"type":"string"},"description":"Bound series names; omit for every readable bound series."},"within":{"enum":["15m","1h","24h","7d","30d"],"default":"24h"}}}""");
        Schema(w, "LatestSeriesResult", """{"type":"object","required":["items"],"properties":{"items":{"type":"array","items":{"type":"object","required":["id","values"],"properties":{"id":{"type":"string","format":"uuid"},"values":{"type":"object","additionalProperties":{"type":["object","null"],"properties":{"value":{"type":"number"},"time":{"type":"string","format":"date-time"}}}}}}}}}""");
    }
}
