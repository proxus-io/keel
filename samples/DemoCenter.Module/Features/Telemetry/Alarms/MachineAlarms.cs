using Keel;

namespace DemoCenter.Module;

#region demo:rules
/// <summary>
/// Alarm rules over the machine readings (code-first, next to the entity: a partial declaration of <see cref="MachineReading"/>). The
/// evaluator aggregates per machine and minute in ClickHouse and keeps an alarm per rule and machine; the asset (<c>ScopeEntity</c>) decides
/// who sees it — the same object permissions as the asset itself.
/// </summary>
// Robot 07's vibration anomaly (one hour, day 12 of the cycle): the worst minute above 6 mm/s for two minutes raises, below 5.5 clears.
[Alarm("HighVibration", AlarmCondition.Above, Caption = "High vibration", Severity = AlarmSeverity.Critical,
    Member = nameof(Vibration), Aggregate = TrendAggregate.Max, High = 6, Deadband = 0.5, OnDelaySeconds = 120,
    Scope = nameof(MachineId), ScopeEntity = typeof(Asset), Roles = [DemoRoles.Manager],
    Message = "{scope}: vibration {value} above {threshold}")]
// The Izmir wrapper (and the Globex crane) run above 3 mm/s all the time: always active, invisible to persona "plant".
[Alarm("VibrationWatch", AlarmCondition.Above, Caption = "Vibration watch", Severity = AlarmSeverity.Warning,
    Member = nameof(Vibration), High = 3, Deadband = 0.2, OnDelaySeconds = 300,
    Scope = nameof(MachineId), ScopeEntity = typeof(Asset), Roles = [DemoRoles.Manager],
    Message = "{scope}: average vibration {value} above {threshold}")]
// Oven 2's six-hour gap (day 27 of the cycle): stale after 15 minutes without readings. Fleet reference: when the whole feed stops (the
// demo seed is not running), no machine goes stale.
[Alarm("Stale", AlarmCondition.NoData, Caption = "No data", Severity = AlarmSeverity.Warning, StaleSeconds = 900,
    StaleReference = AlarmStaleReference.Fleet, Scope = nameof(MachineId), ScopeEntity = typeof(Asset), Roles = [DemoRoles.Manager],
    Message = "{scope} sends no readings")]
public sealed partial class MachineReading;
#endregion
