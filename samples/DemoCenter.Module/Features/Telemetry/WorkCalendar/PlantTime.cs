using Keel;
using Keel.Criteria;
using Keel.Views;

namespace DemoCenter.Module;

#region demo:plant-time
/// <summary>
/// Plant time (feature telemetry.work-calendar): "this production day" is cut per row in each plant's own zone and calendar (06:00 to
/// 06:00 at the site), so Kenji in Tokyo and Carla in Chicago see the same numbers as the plants. "Yesterday per plant" groups by the
/// plant with <c>lastProductionDay</c>, each plant's own yesterday; the shift trend buckets machine signals by the production date and
/// shift stored with every row at ingest.
/// </summary>
public sealed class PlantTimeDashboard : Dashboard
{
    public override string Name => "PlantTime";

    public override void Configure(DashboardBuilder d) => d
        .Caption("Plant time")
        .Kpi("BursaToday", ProductionCount.EntityId, k => k.Caption("Good parts this production day · Bursa").Sum(ProductionCount.Fields.Good)
            .Where(Today(1)).Span(4))
        .Kpi("BerlinToday", ProductionCount.EntityId, k => k.Caption("Good parts this production day · Berlin").Sum(ProductionCount.Fields.Good)
            .Where(Today(7)).Span(4))
        .Kpi("ChicagoToday", ProductionCount.EntityId, k => k.Caption("Good parts this production day · Chicago").Sum(ProductionCount.Fields.Good)
            .Where(Today(10)).Span(4))
        .Chart("YesterdayPerPlant", ProductionCount.EntityId, c => c.Caption("Yesterday per plant (each plant's production day)")
            .GroupBy(ProductionCount.Fields.SiteId).Sum(ProductionCount.Fields.Good).Kind(DashboardChartKind.Bar)
            .Where(Crit.InPeriod(ProductionCount.Fields.CountedAt, DatePeriod.LastProductionDay)).Span(12))
        .Trend("ShiftTrend", MachineSignal.EntityId, "Signals", range: "7d", caption: "Machine signals per shift", bucket: "shift");

    private static CriteriaNode Today(int site) => Crit.And(
        Crit.Eq(ProductionCount.Fields.SiteId, Operand.Of(MachineSeed.FacilityId(site))),
        Crit.InPeriod(ProductionCount.Fields.CountedAt, DatePeriod.ProductionDay));
}

// The shift trend's chart; a raise outside the plant's working time is not an alarm (night shift excluded, holidays off).
[TrendChart("Signals", nameof(Value), Caption = "Signals by name", SplitBy = nameof(Signal), DefaultRange = "7d")]
[Alarm("PowerPeak", AlarmCondition.Above, Caption = "Power peak during day shifts", Severity = AlarmSeverity.Warning,
    Member = nameof(Value), Aggregate = TrendAggregate.Max, High = 165, Deadband = 5, OnDelaySeconds = 600,
    Scope = nameof(MachineId), ScopeEntity = typeof(Machine), Roles = [DemoRoles.Manager],
    Calendar = AlarmCalendar.WorkingTime, Shifts = ["Early", "Late"],
    Message = "{scope}: signal {value} above {threshold} during a day shift")]
public sealed partial class MachineSignal;
#endregion
