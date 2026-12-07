namespace Keel.Metadata;

/// <summary>
/// A time-series property of an entity (<see cref="TimeSeriesAttribute"/> or <see cref="TimeSeriesRollupAttribute"/>; generated, never
/// built by reflection). The datapoints stay in the source telemetry table; the descriptor binds them to the object by reference. Member
/// references are names, resolved and validated against the composed model at startup (<see cref="ModelRegistry.SourceOf"/>).
/// </summary>
public sealed class TimeSeriesDescriptor
{
    public required string Name { get; init; }
    public required string Caption { get; init; }
    /// <summary>Telemetry entity id holding the readings (null for a rollup).</summary>
    public string? SourceEntityId { get; init; }
    /// <summary>The source's numeric value member.</summary>
    public string? ValueMember { get; init; }
    /// <summary>The source's Guid member holding the object's id.</summary>
    public string? KeyMember { get; init; }
    /// <summary>Optional source member narrowing the rows to <see cref="Tag"/>.</summary>
    public string? TagMember { get; init; }
    public string? Tag { get; init; }
    /// <summary>Declared display unit; null = the source member's unit (<see cref="ModelRegistry.UnitOf"/>).</summary>
    public string? Unit { get; init; }
    public SeriesInterpolation Interpolation { get; init; }
    public TrendAggregate Aggregate { get; init; }
    public SemanticDescriptor? Semantic { get; init; }
    public string DefaultRange { get; init; } = "24h";
    /// <summary>A derived series: the readings of a series of the objects related through a relation end; null for a bound series.</summary>
    public TimeSeriesRollupDescriptor? Rollup { get; init; }

    public bool IsRollup => Rollup is not null;

    public override string ToString() => Name;
}

/// <summary>A rollup over a relation: <see cref="Series"/> of every object reached through the end <see cref="Relation"/>.</summary>
public sealed record TimeSeriesRollupDescriptor(string Relation, string Series);

public sealed partial class EntityDescriptor
{
    /// <summary>Time-series properties (<see cref="TimeSeriesAttribute"/>, then <see cref="TimeSeriesRollupAttribute"/>), in declaration order.</summary>
    public IReadOnlyList<TimeSeriesDescriptor> Series { get; init; } = [];

    /// <summary>Case-sensitive lookup of a time series by name.</summary>
    public TimeSeriesDescriptor? FindSeries(string name)
    {
        foreach (var s in Series)
            if (string.Equals(s.Name, name, StringComparison.Ordinal)) return s;
        return null;
    }

    /// <summary>Index of the series in <see cref="Series"/>; -1 when absent.</summary>
    public int SeriesIndex(TimeSeriesDescriptor series)
    {
        for (var i = 0; i < Series.Count; i++)
            if (ReferenceEquals(Series[i], series)) return i;
        return -1;
    }
}
