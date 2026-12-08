namespace DemoCenter.Module;

/// <summary>
/// The dashboard of feature views.dashboard-expressions, stored by <c>DashboardSeed</c> (DemoCenter.Host) as the admin and shared with the
/// organization: every widget derives its numbers in the browser — expression queries over hidden operand queries and transformations
/// of the frames — from queries that still run as the viewer.
/// </summary>
public static class AnalysisDashboards
{
    public static readonly Guid AnalysisId = DemoSeeds.Id("dadb0a4d", 5);

    /// <summary>The document with the machine names filled in (split series are keyed by machine id).</summary>
    public static string Analysis() => AnalysisJson().Replace("\"$names\"", PlantDashboards.MachineNames(), StringComparison.Ordinal);

    #region demo:analysis
    /// <summary>
    /// "Sales and plant analysis": the cancellation rate and the average order as expressions over hidden counts and sums
    /// (<c>$B / $A * 100</c>, <c>$A / $B</c>); each region's share of revenue (<c>calculateField</c> with a reducer over the column); a region
    /// summary that computes, renames and sorts; a region × status matrix (<c>pivot</c>) of raw orders; the temperature spread per machine
    /// (<c>$A["Max(Value)"] - $A["Min(Value)"]</c>, paired by machine and streamed live) and the average temperature in °F.
    /// </summary>
    private static string AnalysisJson() => """
        {"schema":"keel.dashboard/v1","title":{"en":"Sales and plant analysis","tr":"Satış ve tesis analizi"},"folder":"Analysis",
         "tags":["expressions","transformations"],
         "time":{"from":"now-90d","quickRanges":["now-24h","now-7d","now-30d","now-90d","thisYear"]},
         "elements":{
           "cancelRate":{"type":"stat","title":{"en":"Cancellation rate","tr":"İptal oranı"},
             "description":{"en":"Expression C = $B / $A * 100 over two hidden counts.","tr":"C ifadesi = $B / $A * 100 (iki gizli sayım üzerinden)."},
             "queries":[{"ref":"A","hidden":true,"source":"entity","entity":"Demo.Order","timeField":"OrderedOn","aggregates":[{"fn":"count"}]},
               {"ref":"B","hidden":true,"source":"entity","entity":"Demo.Order","timeField":"OrderedOn",
                 "filter":{"field":"Status","op":"eq","value":"Cancelled"},"aggregates":[{"fn":"count"}]},
               {"ref":"C","source":"expression","expression":"$B / $A * 100","name":{"en":"Cancelled","tr":"İptal"},"unit":"percent"}],
             "fieldConfig":{"defaults":{"decimals":1,"color":{"mode":"thresholds"},
               "thresholds":[{"value":null,"color":"green"},{"value":5,"color":"orange"},{"value":10,"color":"red"}]}},
             "options":{"graph":"none"}},
           "aov":{"type":"stat","title":{"en":"Average order (revenue ÷ orders)","tr":"Ortalama sipariş (ciro ÷ sipariş)"},
             "queries":[{"ref":"A","hidden":true,"source":"entity","entity":"Demo.Order","timeField":"OrderedOn",
                 "filter":{"field":"Status","op":"ne","value":"Cancelled"},"aggregates":[{"field":"Total","fn":"sum"}]},
               {"ref":"B","hidden":true,"source":"entity","entity":"Demo.Order","timeField":"OrderedOn",
                 "filter":{"field":"Status","op":"ne","value":"Cancelled"},"aggregates":[{"fn":"count"}]},
               {"ref":"C","source":"expression","expression":"$A / $B","name":{"en":"Average order","tr":"Ortalama sipariş"}}],
             "fieldConfig":{"defaults":{"decimals":0}},"options":{"graph":"none"}},
           "fahrenheit":{"type":"stat","title":{"en":"Average temperature (°F)","tr":"Ortalama sıcaklık (°F)"},
             "queries":[{"ref":"A","source":"telemetry","entity":"Demo.MachineSignal",
               "filter":{"field":"Signal","op":"eq","value":"temperature"},"series":[{"field":"Value","fn":"avg"}]}],
             "transformations":[{"kind":"calculateField","expression":"[Avg(Value)] * 1.8 + 32","alias":"Fahrenheit","unit":"[degF]","replace":true}],
             "fieldConfig":{"defaults":{"decimals":1}}},
           "regionShare":{"type":"bar","title":{"en":"Share of revenue by region","tr":"Bölgelere göre ciro payı"},
             "queries":[{"ref":"A","source":"entity","entity":"Demo.Order","timeField":"OrderedOn","groupBy":"Region",
               "aggregates":[{"field":"Total","fn":"sum"}]}],
             "transformations":[{"kind":"calculateField","expression":"[Sum(Total)] / sum([Sum(Total)]) * 100","alias":"Share","unit":"percent",
               "replace":true},{"kind":"sortBy","field":"Share","desc":true}],
             "fieldConfig":{"defaults":{"decimals":1}},"options":{"showValues":true}},
           "regionSummary":{"type":"table","title":{"en":"Region summary","tr":"Bölge özeti"},
             "queries":[{"ref":"A","source":"entity","entity":"Demo.Order","timeField":"OrderedOn","groupBy":"Region",
               "aggregates":[{"field":"Total","fn":"sum"},{"fn":"count"}]}],
             "transformations":[{"kind":"calculateField","expression":"[Sum(Total)] / count","alias":"Average"},
               {"kind":"organize","rename":{"Sum(Total)":{"en":"Revenue","tr":"Ciro"},"count":{"en":"Orders","tr":"Sipariş"},
                 "Average":{"en":"Average order","tr":"Ortalama sipariş"}},"order":["Region","Sum(Total)","count","Average"]},
               {"kind":"sortBy","field":"Sum(Total)","desc":true}],
             "fieldConfig":{"defaults":{"decimals":0}}},
           "matrix":{"type":"table","title":{"en":"Revenue by region and status","tr":"Bölge ve duruma göre ciro"},
             "queries":[{"ref":"A","source":"entity","entity":"Demo.Order","timeField":"OrderedOn","select":["Region","Status","Total"],"take":1000}],
             "transformations":[{"kind":"pivot","row":"Region","column":"Status","value":"Total","fn":"sum"}],
             "fieldConfig":{"defaults":{"decimals":0}}},
           "spread":{"type":"timeseries","title":{"en":"Temperature spread per machine (max − min)","tr":"Makine başına sıcaklık aralığı (en yüksek − en düşük)"},
             "time":{"from":"now-24h"},
             "queries":[{"ref":"A","hidden":true,"source":"telemetry","entity":"Demo.MachineSignal",
                 "filter":{"field":"Signal","op":"eq","value":"temperature"},
                 "series":[{"field":"Value","fn":"max"},{"field":"Value","fn":"min"}],"splitBy":"MachineId","top":12,"live":{"mode":"window","maxHz":1}},
               {"ref":"B","source":"expression","expression":"$A[\"Max(Value)\"] - $A[\"Min(Value)\"]","unit":"Cel"}],
             "fieldConfig":{"defaults":{"decimals":1},"overrides":["$names"]},
             "options":{"legend":{"mode":"list","placement":"bottom"}}}},
         "layout":{"kind":"grid","sections":[
           {"id":"kpis","items":[{"element":"cancelRate","x":0,"y":0,"w":8,"h":4},{"element":"aov","x":8,"y":0,"w":8,"h":4},
             {"element":"fahrenheit","x":16,"y":0,"w":8,"h":4}]},
           {"id":"regions","title":{"en":"Regions","tr":"Bölgeler"},"items":[{"element":"regionShare","x":0,"y":0,"w":8,"h":9},
             {"element":"regionSummary","x":8,"y":0,"w":8,"h":9},{"element":"matrix","x":16,"y":0,"w":8,"h":9}]},
           {"id":"plant","title":{"en":"Plant","tr":"Tesis"},"items":[{"element":"spread","x":0,"y":0,"w":24,"h":10}]}]}}
        """;
    #endregion
}
