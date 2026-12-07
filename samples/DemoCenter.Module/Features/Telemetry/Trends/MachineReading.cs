using Keel;

namespace DemoCenter.Module;

#region demo:entity
/// <summary>
/// One reading per machine and minute, stored in ClickHouse (database <c>demo</c>, MergeTree ordered by tenant, machine and time).
/// Telemetry cannot reference PostgreSQL entities, so <see cref="MachineId"/> is a plain Guid: the charts name the entity it points to
/// (<c>ScopeEntity</c>), which puts a Trends tab on that entity's detail view, filtered to the object.
/// </summary>
[Telemetry(nameof(Timestamp), OrderBy = [nameof(MachineId)], TtlDays = 400)]
// Fleet: one line per machine, average with the min/max band.
[TrendChart("Fleet", nameof(Temperature), Caption = "Temperature by machine", SplitBy = nameof(Machine), DefaultRange = "7d")]
// On the asset's detail view (Trends tab): temperature, then pressure and vibration on two unit axes.
[TrendChart("Temperature", nameof(Temperature), Scope = nameof(MachineId), ScopeEntity = typeof(Asset), DefaultRange = "24h")]
[TrendChart("Process", nameof(Pressure), nameof(Vibration), Caption = "Pressure and vibration", Aggregate = TrendAggregate.Max,
    Envelope = false, Scope = nameof(MachineId), ScopeEntity = typeof(Asset), DefaultRange = "24h")]
[Semantic("saref:Measurement")]
public sealed partial class MachineReading
{
    /// <summary>The <see cref="Asset"/> (equipment) that sent the reading.</summary>
    public Guid MachineId { get; set; }

    /// <summary>The machine's asset code, for readable split keys.</summary>
    [Member(LowCardinality = true)]
    public string Machine { get; set; } = "";

    // Unit semantics (feature model.semantics): QUDT unit and quantity kind, UCUM code — next to the display symbol.
    [Member(Unit = "°C", UnitIri = "unit:DEG_C", QuantityKind = "quantitykind:Temperature", Ucum = "Cel")]
    public double Temperature { get; set; }

    [Member(Unit = "bar", UnitIri = "unit:BAR", QuantityKind = "quantitykind:Pressure", Ucum = "bar")]
    public double Pressure { get; set; }

    [Member(Unit = "mm/s", UnitIri = "unit:MilliM-PER-SEC", QuantityKind = "quantitykind:Velocity", Ucum = "mm/s")]
    public double Vibration { get; set; }

    public DateTimeOffset Timestamp { get; set; }
}
#endregion
