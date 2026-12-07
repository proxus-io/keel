namespace Keel;

/// <summary>The aggregate a trend chart plots per time bucket (the min/max envelope is drawn in addition when enabled).</summary>
public enum TrendAggregate : byte
{
    Avg,
    Min,
    Max,
    Sum,
    Count,
    /// <summary>The value with the latest time in the bucket.</summary>
    Last,
}

/// <summary>
/// Declares a default trend chart of a <see cref="TelemetryAttribute"/> class (repeatable): time-bucketed aggregates of numeric
/// <paramref name="members"/> over a time range. Charts are UI metadata only: what a caller can plot is still decided by its permissions
/// (unreadable members are removed from the chart, a chart without readable members disappears). Validated by the generator (KEEL038).
/// <code>
/// [TrendChart("Climate", nameof(Temperature), nameof(Pressure), SplitBy = nameof(MachineId), Scope = nameof(MachineId),
///     ScopeEntity = typeof(Machine), DefaultRange = "24h")]
/// </code>
/// </summary>
/// <param name="name">Chart id within the entity: a C# identifier (also the translation key <c>trend:{EntityId}.{name}</c>).</param>
/// <param name="members">Numeric (int, long, decimal, double) members to plot, one series (per split key) each.</param>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = true)]
public sealed class TrendChartAttribute(string name, params string[] members) : Attribute
{
    public string Name { get; } = name;
    public string[] Members { get; } = members;
    /// <summary>Caption; default: the name split into words.</summary>
    public string? Caption { get; set; }
    /// <summary>Aggregate of the plotted line. Default <see cref="TrendAggregate.Avg"/>.</summary>
    public TrendAggregate Aggregate { get; set; } = TrendAggregate.Avg;
    /// <summary>Draw the min/max band of every bucket around the line. Default true.</summary>
    public bool Envelope { get; set; } = true;
    /// <summary>Optional member (string, enum, Guid, int, long or bool) whose values split the chart into one series each (top N by rows).</summary>
    public string? SplitBy { get; set; }
    /// <summary>
    /// Optional <c>Guid</c> member holding the id of a <see cref="ScopeEntity"/> object: the chart is then also shown on that entity's
    /// detail view (tab "Trends"), filtered to the object (<c>Scope = id</c>). Both or neither must be set.
    /// </summary>
    public string? Scope { get; set; }
    /// <summary>The [Entity] class whose detail view shows this chart filtered by <see cref="Scope"/>.</summary>
    public Type? ScopeEntity { get; set; }
    /// <summary>Initial range preset: <c>15m</c>, <c>1h</c>, <c>24h</c>, <c>7d</c> or <c>30d</c>. Default <c>24h</c>.</summary>
    public string DefaultRange { get; set; } = "24h";
}
