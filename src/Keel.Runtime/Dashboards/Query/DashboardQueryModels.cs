using System.Text.Json;

namespace Keel.Runtime.Dashboards.Query;

/// <summary>
/// Body of <c>POST /api/dashboards/query</c> (wire contract <c>DashboardQueryRequest</c> in keel-react <c>dashboards/model/wire.ts</c>):
/// the dashboard time, variable values, the context object and up to <see cref="DashboardQueryLimits.MaxQueries"/> widget queries.
/// Each query keeps its raw JSON (<see cref="DashboardQueryItem.Query"/>) and is parsed on its own (<see cref="WidgetQueryJson"/>) so a
/// malformed query fails only itself.
/// </summary>
public sealed record DashboardQueryRequest(
    DashboardTimeSpec Time,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Variables,
    DashboardContextRef? Context,
    IReadOnlyList<DashboardQueryItem> Queries);

/// <summary>A dashboard or widget time: <c>from</c>/<c>to</c> tokens (relative, period or ISO) and the anchor zone.</summary>
public sealed record DashboardTimeSpec(string From, string? To, string? Zone);

/// <summary>The context object of a context dashboard (variable <c>this</c>).</summary>
public sealed record DashboardContextRef(string Entity, Guid Id);

/// <summary>One widget query of the batch: widget id, target point count, the raw query and an optional time override.</summary>
public sealed record DashboardQueryItem(string Widget, string Ref, int? Width, JsonElement Query, DashboardTimeSpec? Time);

/// <summary>Limits of the batch endpoint.</summary>
public static class DashboardQueryLimits
{
    public const int MaxQueries = 64, MaxVariables = 64, MaxVariableValues = 200, MaxValueLength = 256;
    public const int MaxRows = 1000, DefaultRows = 100, MaxPoints = 5000, DefaultPoints = 300, MaxAlarms = 200, DefaultAlarms = 50;
    public const int MaxNameLength = 64, MaxTokenLength = 64;
    /// <summary>Request body cap (bytes); the host's <c>Keel:Http:MaxRequestBodyBytes</c> applies when smaller.</summary>
    public const int MaxBodyBytes = 512 * 1024;
    /// <summary>JSON nesting accepted in the body: the criteria depth of the list API plus the envelope.</summary>
    public const int MaxDepth = Json.JsonLimits.MaxDepth * 2 + 8;
    /// <summary>Variable value meaning "all" (no restriction) of an object or choice variable with <c>includeAll</c>.</summary>
    public const string AllMarker = "$__all";
    /// <summary>The variable bound to the context object.</summary>
    public const string ThisVariable = "this";
}

/// <summary>Source of a widget query (<c>WidgetQuery.source</c>).</summary>
public enum WidgetQuerySource : byte { Entity, Telemetry, Latest, ObjectSeries, Alarms }

/// <summary>An aggregate (<c>{field?, fn}</c>) of an entity query or a series spec (<c>{field, fn}</c>).</summary>
public sealed record WidgetAggregate(string? Field, string Fn);

/// <summary>A sort spec of an entity query.</summary>
public sealed record WidgetSort(string Field, bool Desc);

/// <summary>Object ids of a latest / object-series / alarm query: literal GUIDs or a variable reference (<c>{"param":"x"}</c>).</summary>
public sealed record WidgetIds(IReadOnlyList<Guid> Ids, string? Param);

/// <summary>A parsed widget query (doc.ts <c>WidgetQuery</c>); members not used by <see cref="Source"/> stay null.</summary>
public sealed record WidgetQuery
{
    public required WidgetQuerySource Source { get; init; }
    public required string Ref { get; init; }
    public string? Entity { get; init; }
    /// <summary>Criteria with variable references (<c>{"field","op","param"}</c>), substituted before the query runs.</summary>
    public JsonElement? Filter { get; init; }
    public string? TimeField { get; init; }
    public string? GroupBy { get; init; }
    public IReadOnlyList<WidgetAggregate> Aggregates { get; init; } = [];
    public IReadOnlyList<string>? Select { get; init; }
    public IReadOnlyList<WidgetSort> Sort { get; init; } = [];
    public int? Take { get; init; }
    public bool Compare { get; init; }
    /// <summary>Telemetry / object series specs (<c>fn</c>: avg, min, max, sum, count, last).</summary>
    public IReadOnlyList<WidgetAggregate> Series { get; init; } = [];
    public string? SplitBy { get; init; }
    public int? Top { get; init; }
    public string? Bucket { get; init; }
    /// <summary>Live streaming was asked for (the response carries a subscription key; values stream over SSE).</summary>
    public string? LiveMode { get; init; }
    /// <summary>Latest: series names (null = every readable bound series); within window token.</summary>
    public IReadOnlyList<string>? SeriesNames { get; init; }
    public string? Within { get; init; }
    public WidgetIds? Ids { get; init; }
    /// <summary>Alarms: active | unacknowledged | all (default: open alarms) and the minimum severity.</summary>
    public string? State { get; init; }
    public string? MinSeverity { get; init; }
}
