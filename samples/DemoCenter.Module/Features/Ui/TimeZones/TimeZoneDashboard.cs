using Keel.Criteria;
using Keel.Views;

namespace DemoCenter.Module;

#region demo:dashboard
/// <summary>
/// Relative periods in the viewer's zone: "today" and "this week" are tokens (<c>inPeriod</c>), resolved per request where the
/// caller is: Kenji in Tokyo, Carla in Chicago (Sunday weeks from her US formats). One tile is pinned to the plant's zone instead, so it
/// shows the same number for everyone. The trend's buckets follow the viewer's wall clock (6 h buckets start at local midnight).
/// </summary>
public sealed class TimeZoneDashboard : Dashboard
{
    public override string Name => "TimeZones";

    public override void Configure(DashboardBuilder d) => d
        .Caption("Time zones")
        // A calendar comparison: today (this week) against yesterday (last week), both cut in the viewer's zone.
        .Kpi("Today", Order.EntityId, k => k.Caption("Orders today").Count()
            .CompareTo(Order.Fields.OrderedOn, ComparePeriod.Day))
        .Kpi("ThisWeek", Order.EntityId, k => k.Caption("Orders this week").Count()
            .CompareTo(Order.Fields.OrderedOn, ComparePeriod.Week))
        // Pinned to the plant's zone: the same month boundaries for every viewer.
        .Kpi("PlantMonth", Order.EntityId, k => k.Caption("Revenue this month (Istanbul)").Sum(Order.Fields.Total)
            .CompareTo(Order.Fields.OrderedOn, ComparePeriod.Month, timeZone: "Europe/Istanbul"))
        // A filter token: the last 30 local days including today, never frozen into dates.
        .Kpi("Last30", Order.EntityId, k => k.Caption("Orders, last 30 days").Count()
            .Where(Crit.InPeriod(Order.Fields.OrderedOn, DatePeriod.LastNDays, days: 30)))
        .List("ThisWeekOrders", Order.EntityId, l => l.Caption("This week's orders")
            .Where(Crit.InPeriod(Order.Fields.OrderedOn, DatePeriod.ThisWeek))
            .Sort(Order.Fields.OrderedOn, descending: true).Take(10).Span(12))
        .Trend("Fleet", MachineReading.EntityId, "Fleet", range: "24h", caption: "Fleet temperature, local buckets");
}
#endregion
