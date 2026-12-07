using Keel.Query;
using Keel.Views;

namespace DemoCenter.Module;

#region demo:list
/// <summary>List defaults in C#: column order and widths, initial sort and grouping. Users can still change all of it.</summary>
public sealed class OrderViews : EntityViews<Order>
{
    public override void Configure(ViewsBuilder v)
    {
        v.List(l => l
            .Column(Order.Fields.Number, width: 120)
            .Columns(Order.Fields.CustomerId, Order.Fields.Status, Order.Fields.Region)
            .Column(Order.Fields.Total, width: 120)
            .Column(Order.Fields.OrderedOn, width: 130)
            .SortBy(Order.Fields.OrderedOn, desc: true)
            .ThenBy(Order.Fields.Number));
        #region demo:grid
        // A named list with default footer totals: the server counts and sums the whole filtered set (not just the loaded rows).
        // Users resize, reorder, freeze columns and change totals; their variants save it.
        v.List("Grid", l => l
            .Caption("Orders (grid tools)")
            .Column(Order.Fields.Number, width: 120, summary: AggregateFunction.Count)
            .Columns(Order.Fields.CustomerId, Order.Fields.Status, Order.Fields.Region)
            .Column(Order.Fields.Total, width: 130, summary: AggregateFunction.Sum)
            .Column(Order.Fields.OrderedOn, width: 130)
            .SortBy(Order.Fields.OrderedOn, desc: true));
        #endregion
    }
}
#endregion
