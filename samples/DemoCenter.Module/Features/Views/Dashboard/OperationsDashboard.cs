using Keel.Criteria;
using Keel.Views;

namespace DemoCenter.Module;

#region demo:dashboard
/// <summary>
/// A dashboard declared in C#: KPI tiles (with the change against the previous 30 days), a chart over groups, the latest orders and the
/// fleet's temperature trend. Every tile queries through the regular APIs, so it shows exactly what the caller may read: a role that
/// cannot read a widget's entity or member never receives that widget. Live changes refresh the tiles; the whole board also reloads
/// every 60 seconds.
/// </summary>
public sealed class OperationsDashboard : Dashboard
{
    public override string Name => "Operations";

    public override void Configure(DashboardBuilder d) => d
        .Caption("Operations")
        .RefreshSeconds(60)
        .Kpi("NewOrders", Order.EntityId, k => k.Caption("New orders").Count()
            .Where(Crit.Eq(Order.Fields.Status, Operand.Of("New")))
            .CompareTo(Order.Fields.OrderedOn, 30))
        .Kpi("Revenue", Order.EntityId, k => k.Caption("Revenue (30 days)").Sum(Order.Fields.Total).CompareTo(Order.Fields.OrderedOn, 30))
        .Kpi("OpenIssues", Issue.EntityId, k => k.Caption("Open issues").Count()
            .Where(Crit.Eq(Issue.Fields.Status, Operand.Of("Open"))))
        .Kpi("AverageOrder", Order.EntityId, k => k.Caption("Average order").Avg(Order.Fields.Total))
        .Chart("RevenueByRegion", Order.EntityId, c => c.Caption("Revenue by region").GroupBy(Order.Fields.Region).Sum(Order.Fields.Total))
        .Chart("IssuesByStatus", Issue.EntityId, c => c.Caption("Issues by status").GroupBy(Issue.Fields.Status).Kind(DashboardChartKind.Donut).Count())
        .List("LatestOrders", Order.EntityId, l => l.Caption("Latest orders").Sort(Order.Fields.OrderedOn, descending: true).Take(5))
        .Text("About", """
            ### Operations
            Tiles follow **your permissions**: switch the persona to see widgets disappear.

            - KPIs compare the last 30 days with the 30 days before
            - Click a row of *Latest orders* to open it
            """)
        .Trend("Fleet", MachineReading.EntityId, "Fleet", range: "7d", caption: "Fleet temperature");
}
#endregion
