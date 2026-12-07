using Keel.Criteria;

namespace Keel.Query;

/// <summary>
/// Generic list/grid query (server-side row model). Every field reference (filter, sort, select, groupBy,
/// aggregates) is validated against generated metadata AND the caller's readable members before SQL is built.
/// <para>Row response: <c>{"rows":[{member:value,..}], "next":"cursor"|null}</c>.
/// Group response (when <see cref="GroupBy"/> is set): <c>{"groups":[{"key":v,"count":n,"aggregates":{"Sum(Price)":x}}]}</c>.</para>
/// </summary>
public sealed class QueryRequest
{
    public CriteriaNode? Filter { get; init; }
    public IReadOnlyList<SortSpec> Sort { get; init; } = [];
    /// <summary>Member paths to return. Null = all readable, non-hidden members (+ key, + reference display paths).</summary>
    public IReadOnlyList<string>? Select { get; init; }
    /// <summary>Single-level grouping member path. When set, rows are not returned, only groups.</summary>
    public string? GroupBy { get; init; }
    public IReadOnlyList<AggregateSpec> Aggregates { get; init; } = [];
    /// <summary>Page size. Clamped to [1, 1000]. Default 100.</summary>
    public int Take { get; init; } = 100;
    /// <summary>Opaque keyset cursor returned as <c>next</c> by the previous page.</summary>
    public string? After { get; init; }
    /// <summary>Telemetry: inclusive lower bound on the time member. Required for telemetry entities.</summary>
    public DateTimeOffset? From { get; init; }
    /// <summary>Telemetry: exclusive upper bound on the time member. Required for telemetry entities.</summary>
    public DateTimeOffset? To { get; init; }
    /// <summary>
    /// Tree entities (<see cref="HierarchyAttribute"/>): one level of the tree as the caller sees it. Rows are the readable children of
    /// <see cref="TreeLevel.Parent"/>, or (null parent) the visible roots: readable nodes whose parent is null or not readable. Each row
    /// carries <c>"$hasChildren"</c> (some readable child exists). Combined with <see cref="Filter"/> by AND.
    /// </summary>
    public TreeLevel? Tree { get; init; }
    /// <summary>Anchor zone (IANA) of relative dates in <see cref="Filter"/> (<c>today</c>, <c>inPeriod</c>) for this request, e.g. a
    /// dashboard showing "this week" in the organization's zone; null = the caller's viewer zone.</summary>
    public string? TimeZone { get; init; }
    /// <summary>How relative dates are anchored: <c>business</c> (default: per row in the business zone of entities that have one),
    /// <c>viewer</c>, <c>tenant</c> or <c>utc</c>; ignored when <see cref="TimeZone"/> pins a zone.</summary>
    public string? ZoneMode { get; init; }
}

/// <summary>A tree level of a <see cref="QueryRequest"/>: the children of <see cref="Parent"/>, or the visible roots when null.</summary>
public sealed record TreeLevel(Guid? Parent);

public sealed record SortSpec(string Field, bool Descending = false);

public enum AggregateFunction : byte { Count, Sum, Min, Max, Avg }

public sealed record AggregateSpec(string Field, AggregateFunction Function);
