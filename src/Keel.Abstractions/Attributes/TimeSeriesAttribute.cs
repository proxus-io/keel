namespace Keel;

/// <summary>How a client draws a series between points (metadata only: the server never fills gaps).</summary>
public enum SeriesInterpolation : byte
{
    /// <summary>Straight lines between points (continuous measurements: temperature, pressure).</summary>
    Linear,
    /// <summary>The value holds until the next point (set points, states, counters).</summary>
    Step,
    /// <summary>Points only, never connected (sparse events, samples).</summary>
    None,
}

/// <summary>
/// Declares a time-series property of an [Entity] (repeatable): the readings of a [Telemetry] entity (<paramref name="source"/>) whose
/// <see cref="Key"/> member holds the object's id, its numeric <paramref name="member"/> optionally narrowed to one tag
/// (<see cref="TagMember"/> = <see cref="Tag"/>, for long "metric/value" tables). The datapoints stay in ClickHouse; the object only holds
/// the binding (unit, interpolation, default aggregate, semantic id). Series are read through
/// <c>POST /api/data/{entity}/{id}/series/query</c>, <c>POST /api/series/latest</c> and the MCP tool <c>keel_timeseries</c>.
/// <para>
/// Security: a series is readable when the object is readable, the series is not denied like a member (role member rules accept series
/// names: <c>.DenyMembers(Machine.EntityId, Read, "Temperature")</c>), and the source telemetry is readable — its type, the key, time,
/// value and tag members, and its object rules, which filter the readings in SQL like every telemetry query. Validated by the generator
/// (KEEL057, KEEL059) and at startup.
/// </para>
/// <code>
/// [TimeSeries("Temperature", typeof(MachineSample), nameof(MachineSample.Value), Key = nameof(MachineSample.MachineId),
///     TagMember = nameof(MachineSample.Signal), Tag = "temperature", Unit = "°C", Interpolation = SeriesInterpolation.Linear)]
/// </code>
/// </summary>
/// <param name="name">Series name: a C# identifier, unique among the entity's members, collections and series.</param>
/// <param name="source">The [Telemetry] class holding the readings.</param>
/// <param name="member">Its numeric (int, long, decimal, double) member with the values.</param>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = true)]
public sealed class TimeSeriesAttribute(string name, Type source, string member) : Attribute
{
    public string Name { get; } = name;
    public Type Source { get; } = source;
    public string Member { get; } = member;
    /// <summary>The source's <c>Guid</c> member holding the object's id (required).</summary>
    public string? Key { get; set; }
    /// <summary>Optional source member (string or enum) that names the signal of a row; set together with <see cref="Tag"/>.</summary>
    public string? TagMember { get; set; }
    /// <summary>The <see cref="TagMember"/> value of this series' rows (enum: the member name).</summary>
    public string? Tag { get; set; }
    /// <summary>Caption; default: the name split into words.</summary>
    public string? Caption { get; set; }
    /// <summary>Display unit; default: the source member's <c>Unit</c> (its QUDT/UCUM semantics are inherited as well).</summary>
    public string? Unit { get; set; }
    public SeriesInterpolation Interpolation { get; set; } = SeriesInterpolation.Linear;
    /// <summary>Aggregate used when a request names none (charts, sparklines). Default <see cref="TrendAggregate.Avg"/>.</summary>
    public TrendAggregate Aggregate { get; set; } = TrendAggregate.Avg;
    /// <summary>Optional semantic id (IRI, CURIE, IRDI or OPC UA NodeId), like <see cref="SemanticAttribute"/>.</summary>
    public string? Semantic { get; set; }
    /// <summary>Initial range preset of charts: <c>15m</c>, <c>1h</c>, <c>24h</c>, <c>7d</c> or <c>30d</c>. Default <c>24h</c>.</summary>
    public string DefaultRange { get; set; } = "24h";
}

/// <summary>
/// Declares a derived series of an [Entity] (repeatable): the readings of <paramref name="series"/> of every object related through the
/// relation end <paramref name="relation"/>, aggregated per bucket (e.g. a line's average machine temperature). The related objects are
/// found through the graph engine with the caller's permissions (unreadable objects are absent, and so are their readings), at most
/// <c>GraphLimits.HardFanOut</c> (50) of them; a rollup over more reports <c>truncated</c>. No formula language: only a declared series
/// of the related entity and a fixed aggregate. Validated by the generator (KEEL058) and at startup (the relation and series must exist).
/// <code>
/// [TimeSeriesRollup("AvgTemperature", "machines", "Temperature", Aggregate = TrendAggregate.Avg)]
/// </code>
/// </summary>
/// <param name="name">Series name: a C# identifier, unique among the entity's members, collections and series.</param>
/// <param name="relation">Relation end name on this entity (e.g. the inverse <c>machines</c> of <c>Machine.installedIn</c>).</param>
/// <param name="series">A [TimeSeries] of the related entity.</param>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = true)]
public sealed class TimeSeriesRollupAttribute(string name, string relation, string series) : Attribute
{
    public string Name { get; } = name;
    public string Relation { get; } = relation;
    public string Series { get; } = series;
    /// <summary>The aggregate over all readings of the related objects in a bucket. Default <see cref="TrendAggregate.Avg"/>.</summary>
    public TrendAggregate Aggregate { get; set; } = TrendAggregate.Avg;
    public string? Caption { get; set; }
    public string? Semantic { get; set; }
    public string DefaultRange { get; set; } = "24h";
}
