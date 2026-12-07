namespace DemoCenter.Module;

/// <summary>
/// The business dashboard of feature views.runtime-dashboards, stored by <c>DashboardSeed</c> (DemoCenter.Host) as the admin and shared
/// with the <c>Manager</c> role only (sharing scope <c>roles</c>): managers and administrators see it, the viewer persona does not.
/// </summary>
public static class SalesDashboards
{
    public static readonly Guid SalesKpisId = DemoSeeds.Id("dadb0a4d", 3);

    /// <summary>The role the dashboard is shared with.</summary>
    public const string SharedWith = DemoRoles.Manager;

    #region demo:sales-kpis
    /// <summary>
    /// "Sales KPIs" over the last 90 days of orders (<c>timeField</c> OrderedOn): revenue and order count compared with the previous 90 days,
    /// the top customers by revenue (grouped through the reference path <c>Customer.Name</c>), orders by status and by region, the latest
    /// orders as a table and the named list view <c>Grid</c> as a list widget (row → detail). Clicking a status slice cross-filters the
    /// other order widgets.
    /// </summary>
    public static string SalesKpis() => """
        {"schema":"keel.dashboard/v1","title":{"en":"Sales KPIs","tr":"Satış göstergeleri"},"folder":"Sales","tags":["sales","kpi"],
         "time":{"from":"now-90d","quickRanges":["now-30d","now-90d","thisQuarter","thisYear","now-1y"]},
         "elements":{
           "revenue":{"type":"stat","title":{"en":"Revenue","tr":"Ciro"},
             "queries":[{"ref":"A","source":"entity","entity":"Demo.Order","timeField":"OrderedOn","compare":true,
               "filter":{"field":"Status","op":"ne","value":"Cancelled"},"aggregates":[{"field":"Total","fn":"sum"}]}],
             "fieldConfig":{"defaults":{"decimals":0}}},
           "orders":{"type":"stat","title":{"en":"Orders","tr":"Siparişler"},
             "queries":[{"ref":"A","source":"entity","entity":"Demo.Order","timeField":"OrderedOn","compare":true,"aggregates":[{"fn":"count"}]}],
             "fieldConfig":{"defaults":{"decimals":0}}},
           "average":{"type":"stat","title":{"en":"Average order","tr":"Ortalama sipariş"},
             "queries":[{"ref":"A","source":"entity","entity":"Demo.Order","timeField":"OrderedOn","compare":true,
               "aggregates":[{"field":"Total","fn":"avg"}]}],
             "fieldConfig":{"defaults":{"decimals":0}}},
           "cancelled":{"type":"stat","title":{"en":"Cancelled","tr":"İptal edilen"},
             "queries":[{"ref":"A","source":"entity","entity":"Demo.Order","timeField":"OrderedOn","compare":true,
               "filter":{"field":"Status","op":"eq","value":"Cancelled"},"aggregates":[{"fn":"count"}]}],
             "fieldConfig":{"defaults":{"decimals":0,"color":{"mode":"thresholds"},
               "thresholds":[{"value":null,"color":"green"},{"value":10,"color":"orange"},{"value":25,"color":"red"}]}},
             "options":{"deltaInverted":true}},
           "customers":{"type":"bar","title":{"en":"Top customers by revenue","tr":"Ciroya göre ilk müşteriler"},
             "queries":[{"ref":"A","source":"entity","entity":"Demo.Order","timeField":"OrderedOn","groupBy":"Customer.Name",
               "aggregates":[{"field":"Total","fn":"sum"}]}],
             "fieldConfig":{"defaults":{"decimals":0}},"options":{"orientation":"horizontal","top":8,"others":false,"sort":"desc","showValues":true}},
           "status":{"type":"pie","title":{"en":"Orders by status","tr":"Duruma göre siparişler"},
             "queries":[{"ref":"A","source":"entity","entity":"Demo.Order","timeField":"OrderedOn","groupBy":"Status","aggregates":[{"fn":"count"}]}],
             "options":{"donut":true,"legend":"right","labels":"percent"},"crossFilter":true},
           "regions":{"type":"bar","title":{"en":"Revenue by region","tr":"Bölgeye göre ciro"},
             "queries":[{"ref":"A","source":"entity","entity":"Demo.Order","timeField":"OrderedOn","groupBy":"Region",
               "aggregates":[{"field":"Total","fn":"sum"}]}],
             "fieldConfig":{"defaults":{"decimals":0}},"options":{"showValues":true}},
           "latest":{"type":"table","title":{"en":"Latest orders","tr":"Son siparişler"},
             "queries":[{"ref":"A","source":"entity","entity":"Demo.Order","timeField":"OrderedOn",
               "select":["Number","Customer.Name","Status","Total","OrderedOn"],"sort":[{"field":"OrderedOn","desc":true}],"take":10}],
             "fieldConfig":{"defaults":{"decimals":2}}},
           "grid":{"type":"list","title":{"en":"Orders (named view Grid)","tr":"Siparişler (Grid görünümü)"},
             "options":{"entity":"Demo.Order","view":"Grid","take":8}}},
         "layout":{"kind":"grid","sections":[
           {"id":"kpis","items":[{"element":"revenue","x":0,"y":0,"w":6,"h":4},{"element":"orders","x":6,"y":0,"w":6,"h":4},
             {"element":"average","x":12,"y":0,"w":6,"h":4},{"element":"cancelled","x":18,"y":0,"w":6,"h":4}]},
           {"id":"charts","items":[{"element":"customers","x":0,"y":0,"w":10,"h":9},{"element":"status","x":10,"y":0,"w":7,"h":9},
             {"element":"regions","x":17,"y":0,"w":7,"h":9}]},
           {"id":"rows","title":{"en":"Orders","tr":"Siparişler"},"items":[{"element":"latest","x":0,"y":0,"w":12,"h":10},
             {"element":"grid","x":12,"y":0,"w":12,"h":10}]}]}}
        """;
    #endregion
}
