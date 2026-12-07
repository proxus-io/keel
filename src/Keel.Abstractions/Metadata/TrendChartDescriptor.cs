namespace Keel.Metadata;

/// <summary>
/// A default trend chart of a telemetry entity (<see cref="TrendChartAttribute"/>; generated, never built by reflection). Member
/// references are indexes into <see cref="EntityDescriptor.Members"/>; what a caller sees of a chart is trimmed by its permissions.
/// </summary>
public sealed class TrendChartDescriptor
{
    /// <summary>The <see cref="TrendChartAttribute.DefaultRange"/> presets, shortest first.</summary>
    public static readonly IReadOnlyList<string> RangePresets = ["15m", "1h", "24h", "7d", "30d"];

    public required string Name { get; init; }
    public required string Caption { get; init; }
    /// <summary>Plotted numeric members (indexes), in declaration order.</summary>
    public required IReadOnlyList<int> Members { get; init; }
    public TrendAggregate Aggregate { get; init; }
    public bool Envelope { get; init; } = true;
    /// <summary>Member splitting the chart into series; -1 = none.</summary>
    public int SplitBy { get; init; } = -1;
    /// <summary>Guid member matched against the id of a <see cref="ScopeEntityId"/> object; -1 = not shown on a detail view.</summary>
    public int Scope { get; init; } = -1;
    /// <summary>Entity id whose detail view shows the chart filtered by <see cref="Scope"/>; null when <see cref="Scope"/> is -1.</summary>
    public string? ScopeEntityId { get; init; }
    public string DefaultRange { get; init; } = "24h";
}
