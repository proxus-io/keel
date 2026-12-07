using Keel;

namespace Sample.Telemetry;

/// <summary>ClickHouse MergeTree: ORDER BY (tenant_id, device_id, metric, timestamp), TTL 365 days.</summary>
[Telemetry("Timestamp", OrderBy = ["DeviceId", "Metric"], TtlDays = 365)]
// Trend chart: one line per metric; the Device detail view shows it filtered to the device (tab "Trends").
[TrendChart("Values", nameof(Value), SplitBy = nameof(Metric), Scope = nameof(DeviceId), ScopeEntity = typeof(Device))]
// Alarm: a device whose average reading stays above 90 for a minute (bucket) is raised; below 88 (deadband) it clears.
[Alarm("HighValue", AlarmCondition.Above, Caption = "High reading", Member = nameof(Value), High = 90, Deadband = 2,
    Scope = nameof(DeviceId), ScopeEntity = typeof(Device), Roles = ["TelemetryOperator"], Message = "{scope}: reading {value} above {threshold}")]
// Readings store their device's zone, calendar, production date and shift at ingest.
[BusinessZone(Scope = nameof(DeviceId), ScopeEntity = typeof(Device))]
public sealed partial class SensorReading
{
    public Guid DeviceId { get; set; }

    [Member(LowCardinality = true)]
    public string Metric { get; set; } = "";

    public double Value { get; set; }

    public int Quality { get; set; }

    public DateTimeOffset Timestamp { get; set; }
}
