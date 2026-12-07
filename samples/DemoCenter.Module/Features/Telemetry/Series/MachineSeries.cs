using Keel;

namespace DemoCenter.Module;

#region demo:series
/// <summary>
/// Time-series properties: the machine binds its signals by reference — the datapoints stay in ClickHouse (<see cref="MachineSignal"/>),
/// the object only says where they are, in which unit, how to draw them and how to aggregate them by default. A Series tab appears on the
/// detail view; <c>POST /api/data/Demo.Machine/{id}/series/query</c>, <c>POST /api/series/latest</c> and the MCP tool
/// <c>keel_timeseries</c> read them with the object's, the series' and the telemetry's permissions.
/// </summary>
[TimeSeries("Temperature", typeof(MachineSignal), nameof(MachineSignal.Value), Key = nameof(MachineSignal.MachineId),
    TagMember = nameof(MachineSignal.Signal), Tag = "temperature", Unit = "°C", Semantic = "quantitykind:Temperature")]
[TimeSeries("Vibration", typeof(MachineSignal), nameof(MachineSignal.Value), Key = nameof(MachineSignal.MachineId),
    TagMember = nameof(MachineSignal.Signal), Tag = "vibration", Unit = "mm/s", Aggregate = TrendAggregate.Max)]
[TimeSeries("Power", typeof(MachineSignal), nameof(MachineSignal.Value), Key = nameof(MachineSignal.MachineId),
    TagMember = nameof(MachineSignal.Signal), Tag = "power", Unit = "kW", Interpolation = SeriesInterpolation.Step)]
public sealed partial class Machine;

/// <summary>
/// A derived series: the temperature of every machine installed in the line (the inverse end <c>machines</c> of <c>installedIn</c>),
/// averaged per bucket. The machines are found through the graph engine with the caller's permissions, so a hidden line rolls up nothing.
/// </summary>
[TimeSeriesRollup("AvgTemperature", "machines", "Temperature", Caption = "Average machine temperature")]
public sealed partial class Facility;
#endregion
