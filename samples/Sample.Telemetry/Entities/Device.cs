using System.ComponentModel.DataAnnotations;
using Keel;
using Sample.Inventory;

namespace Sample.Telemetry;

[Entity(DisplayMember = nameof(Name), NavigationGroup = "Telemetry")]
// Time-series properties: the device's readings of one metric (long "metric/value" table), bound by DeviceId and the Metric tag.
[TimeSeries("Temperature", typeof(SensorReading), nameof(SensorReading.Value), Key = nameof(SensorReading.DeviceId),
    TagMember = nameof(SensorReading.Metric), Tag = "temperature", Unit = "°C", Semantic = "quantitykind:Temperature")]
[TimeSeries("Humidity", typeof(SensorReading), nameof(SensorReading.Value), Key = nameof(SensorReading.DeviceId),
    TagMember = nameof(SensorReading.Metric), Tag = "humidity", Unit = "%", Interpolation = SeriesInterpolation.Step,
    Aggregate = TrendAggregate.Max)]
// Business time: the warehouse's zone and calendar (relative periods per row, readings' production day and shift).
[BusinessZone("Warehouse.TimeZone")]
public sealed partial class Device
{
    public Guid Id { get; set; }

    [StringLength(100)]
    public string Name { get; set; } = "";

    [StringLength(64)]
    public string SerialNumber { get; set; } = "";

    [Reference<Warehouse>]
    public Guid WarehouseId { get; set; }

    public DateOnly? InstalledOn { get; set; }
}
