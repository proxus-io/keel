using Keel.Views;

namespace DemoCenter.Module;

#region demo:series-columns
/// <summary>
/// Latest-value columns: a bound time-series property can be a list column. The machines list shows the latest Temperature and Power
/// (value, unit, a status dot; dimmed when older than the <c>telemetry.staleSeconds</c> setting, the reading time in the tooltip). The
/// default list offers every bound series as a hidden column (here Vibration, in the column chooser); <c>Exclude</c> would leave one out.
/// The values come from one <c>POST /api/series/latest</c> for the rendered rows; the columns cannot be sorted, filtered or grouped.
/// </summary>
public sealed class MachineViews : EntityViews<Machine>
{
    public override void Configure(ViewsBuilder v) =>
        v.List(l => l
            .Columns(Machine.Fields.Name, Machine.Fields.Code, Machine.Fields.LineId)
            .Column("Temperature", width: 130)
            .Column("Power", width: 120));
}
#endregion
