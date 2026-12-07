using System.Text.Json;
using Keel.Mcp;
using Keel.Metadata;
using Keel.Runtime;
using Keel.Runtime.Json;
using Keel.Runtime.Telemetry;
using Microsoft.AspNetCore.Http;
using static Keel.AspNetCore.Mcp.McpSchema;

namespace Keel.AspNetCore.Mcp;

/// <summary>
/// <c>keel_timeseries</c> (listed only when ClickHouse is configured and the caller may read some time-series property): the bucketed
/// series of one object, run through <c>POST /api/data/{entity}/{id}/series/query</c> in process (same object, series and telemetry
/// security). Defaults keep a result small (60 buckets, at most 500); <c>keel_describe</c> lists each entity's <c>series</c>.
/// </summary>
internal static class KeelMcpSeriesTools
{
    public const int DefaultPoints = 60, MaxPoints = 500;

    public static void Add(List<McpTool> tools, KeelMcpScope scope) =>
        tools.Add(new(KeelMcpTools.TimeSeries, "Time series of an object",
            "Bucketed values of an object's time-series properties (e.g. a machine's Temperature) over a time range. Series names, units " +
            "and default aggregates: 'series' in keel_describe. Answer: {bucket,times:[epoch ms per bucket],series:[{count:[readings per " +
            "bucket],values:{\"Avg(Temperature)\":[value|null per bucket]}}],truncated}; null is a gap (no reading), never interpolated." +
            KeelMcpTools.Untrusted,
            Object(["entity", "id", "series", "from", "to"],
                Enum("entity", "Entity id of the object.", scope.Series),
                String("id", "Object id.", "uuid"),
                Array("series", "Series names (see keel_describe).", StringItem, SeriesRequest.MaxSeries),
                String("from", "Start (ISO 8601).", "date-time"),
                String("to", "End (ISO 8601).", "date-time"),
                Enum("agg", "Aggregate per bucket; omit for each series' default.", ["avg", "min", "max", "sum", "count", "last"]),
                String("bucket", "\"auto\" (default) or a width such as \"5m\", \"1h\", \"1d\", \"1w\", \"1mo\"."),
                Integer("points", "Target number of buckets for \"auto\".", SeriesRequest.MinPoints, MaxPoints, DefaultPoints),
                String("timeZone", "IANA zone of local buckets (2h-12h, days, weeks, months); default: the caller's zone, not UTC.")),
            new McpToolAnnotations(ReadOnly: true, Destructive: false, Idempotent: true)));

    /// <summary>Validates the arguments and forwards <c>{from,to,bucket,points,timeZone,series:[{field,fn}]}</c> to the REST endpoint.</summary>
    public static Task<RestResult> RunAsync(McpArgs args, KeelMcpScope scope, ModelRegistry registry,
        Func<RequestDelegate, string, string, Guid, byte[], Task<RestResult>> invoke)
    {
        args.Allow("entity", "id", "series", "from", "to", "agg", "bucket", "points", "timeZone");
        var entityId = args.String("entity", required: true)!;
        if (!scope.Series.Contains(entityId) || registry.Find(entityId) is not { } entity) throw new KeelNotFoundException("Unknown entity.");
        var id = args.Guid("id");
        var names = args.Strings("series", SeriesRequest.MaxSeries);
        if (names.Count == 0) throw new KeelQueryException("'series' must name at least one series.");
        var agg = args.String("agg", required: false);
        TrendAggregate? fn = agg is null ? null : SeriesRequestJson.ParseFunction(agg, "agg");
        var points = args.Integer("points", SeriesRequest.MinPoints, MaxPoints) ?? DefaultPoints;
        var body = McpArgs.Body(w =>
        {
            args.Copy(w, "from", "to", "bucket", "timeZone");
            w.WriteNumber("points", points);
            w.WriteStartArray("series");
            foreach (var name in names)
            {
                w.WriteStartObject();
                w.WriteString("field", name);
                // An unknown name keeps "avg": the endpoint answers it with the same 400 as a series the caller cannot read.
                w.WriteString("fn", SeriesBuckets.FunctionName(fn ?? entity.FindSeries(name)?.Aggregate ?? TrendAggregate.Avg));
                w.WriteEndObject();
            }
            w.WriteEndArray();
        });
        return invoke(McpRestBridge.ObjectSeries, entityId, $"/api/data/{entityId}/{id:D}/series/query", id, body);
    }
}
