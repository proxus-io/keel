namespace DemoCenter.Module;

/// <summary>
/// Runtime dashboards of the plant (feature telemetry.live-dashboards): plain <c>keel.dashboard/v1</c> documents, stored by
/// <c>DashboardSeed</c> (DemoCenter.Host) through the admin's session exactly like a save from the builder. Ids
/// <c>dadb0a4d-0000-4000-8000-00000000000n</c>. Nothing here is code-defined: the builder edits these documents like any other.
/// </summary>
public static class PlantDashboards
{
    public static readonly Guid PlantOverviewId = DemoSeeds.Id("dadb0a4d", 1);
    public static readonly Guid MachineDetailId = DemoSeeds.Id("dadb0a4d", 2);
    /// <summary>The personal dashboard of the manager persona (only she sees it).</summary>
    public static readonly Guid ManagerWatchId = DemoSeeds.Id("dadb0a4d", 4);

    /// <summary>Machines with signals (n of <see cref="MachineSeed.MachineId"/>, display name): telemetry splits by the raw machine id.</summary>
    private static readonly (int N, string Name)[] Machines =
        [(1, "Press P1"), (2, "Welder W1"), (3, "Welder W2"), (4, "Robot R1"), (5, "Paint Robot PR1"), (6, "Oven O1"), (7, "Spare Press P2"),
         (8, "Press B1"), (9, "Press C1")];

    /// <summary>Field-config overrides naming the split series of each machine (the split key is the machine id).</summary>
    public static string MachineNames() => string.Join(",", Machines.Select(m =>
        "{\"match\":{\"series\":\"" + MachineSeed.MachineId(m.N).ToString("D") + "\"},\"set\":{\"displayName\":\"" + m.Name + "\"}}"));

    /// <summary>
    /// The documents are plain JSON with a few placeholders: <c>"$signal:x"</c> (signal x of the machines picked in variable
    /// <c>machine</c>), <c>"$names"</c> (the series names above), <c>$machine:n</c> and <c>$facility:n</c> (seeded ids).
    /// </summary>
    private static string Fill(string json)
    {
        foreach (var signal in MachineSignals.Names)
            json = json.Replace($"\"$signal:{signal}\"",
                "{\"and\":[{\"field\":\"Signal\",\"op\":\"eq\",\"value\":\"" + signal + "\"},{\"field\":\"MachineId\",\"op\":\"in\",\"param\":\"machine\"}]}",
                StringComparison.Ordinal);
        json = json.Replace("\"$names\"", MachineNames(), StringComparison.Ordinal);
        for (var n = Machines.Length; n >= 1; n--) json = json.Replace($"$machine:{n}", MachineSeed.MachineId(n).ToString("D"), StringComparison.Ordinal);
        return json.Replace("$facility:1", MachineSeed.FacilityId(1).ToString("D"), StringComparison.Ordinal);
    }

    #region demo:plant-overview
    /// <summary>
    /// "Plant overview": a line variable and a machine variable chained to it (both multi with "All"), KPI tiles, a live temperature
    /// trend per machine (window mode keeps spikes), a gauge of the latest press load, vibration bars per machine, a machine state
    /// timeline from the power signal, open alarms, a plant clock with the current shift and a help text. Shared with the tenant.
    /// </summary>
    public static string PlantOverview() => Fill("""
        {"schema":"keel.dashboard/v1","title":{"en":"Plant overview","tr":"Fabrika genel bakış"},"folder":"Plants","tags":["plant","live"],
         "time":{"from":"now-24h","zone":"business","quickRanges":["now-1h","now-6h","now-24h","today","thisShift","now-7d"]},
         "variables":[
           {"kind":"object","name":"line","label":{"en":"Line","tr":"Hat"},"entity":"Demo.Facility",
            "filter":{"field":"Kind","op":"eq","value":"Line"},"multi":true,"includeAll":true,"default":"all"},
           {"kind":"object","name":"machine","label":{"en":"Machine","tr":"Makine"},"entity":"Demo.Machine","parent":"line",
            "parentMember":"LineId","multi":true,"includeAll":true,"default":"all"}],
         "elements":{
           "machines":{"type":"stat","title":{"en":"Machines","tr":"Makineler"},
             "queries":[{"ref":"A","source":"entity","entity":"Demo.Machine","filter":{"field":"Id","op":"in","param":"machine"},
               "aggregates":[{"fn":"count"}]}],
             "fieldConfig":{"defaults":{"decimals":0,"color":{"mode":"fixed","fixed":"blue"}}},"options":{"graph":"none"}},
           "vibration":{"type":"stat","title":{"en":"Peak vibration","tr":"En yüksek titreşim"},
             "queries":[{"ref":"A","source":"telemetry","entity":"Demo.MachineSignal","filter":"$signal:vibration",
               "series":[{"field":"Value","fn":"max"}],"live":{"mode":"window","maxHz":1}}],
             "fieldConfig":{"defaults":{"unit":"mm/s","decimals":1,"color":{"mode":"thresholds"},
               "thresholds":[{"value":null,"color":"green"},{"value":2.5,"color":"orange"},{"value":4,"color":"red"}]}},
             "options":{"reduce":"max","colorMode":"background"}},
           "temperature":{"type":"stat","title":{"en":"Average temperature","tr":"Ortalama sıcaklık"},
             "queries":[{"ref":"A","source":"telemetry","entity":"Demo.MachineSignal","filter":"$signal:temperature",
               "series":[{"field":"Value","fn":"avg"}],"live":{"mode":"last","maxHz":1}}],
             "fieldConfig":{"defaults":{"unit":"Cel","decimals":1,"color":{"mode":"thresholds"},
               "thresholds":[{"value":null,"color":"green"},{"value":70,"color":"orange"},{"value":90,"color":"red"}]}},
             "options":{"reduce":"mean"}},
           "load":{"type":"gauge","title":{"en":"Press P1 load","tr":"Pres P1 yükü"},
             "description":{"en":"Latest Power reading of Press P1 (rated 160 kW).","tr":"Pres P1'in son güç değeri (anma 160 kW)."},
             "queries":[{"ref":"A","source":"latest","entity":"Demo.Machine","ids":["$machine:1"],"series":["Power"],
               "live":{"mode":"last","maxHz":1}}],
             "fieldConfig":{"defaults":{"unit":"kW","decimals":0,"min":0,"max":200,"color":{"mode":"thresholds"},
               "thresholds":[{"value":null,"color":"green"},{"value":150,"color":"orange"},{"value":180,"color":"red"}]}}},
           "clock":{"type":"clock","options":{"entity":"Demo.Facility","id":"$facility:1","showSeconds":false,"showDate":true}},
           "trend":{"type":"timeseries","title":{"en":"Temperature per machine","tr":"Makine başına sıcaklık"},
             "queries":[{"ref":"A","source":"telemetry","entity":"Demo.MachineSignal","filter":"$signal:temperature",
               "series":[{"field":"Value","fn":"avg"}],"splitBy":"MachineId","top":12,"live":{"mode":"window","maxHz":2}}],
             "fieldConfig":{"defaults":{"unit":"Cel","decimals":1},"overrides":["$names"]},
             "options":{"legend":{"mode":"list","placement":"bottom"},"interpolation":"smooth"}},
           "bars":{"type":"bargauge","title":{"en":"Peak vibration per machine","tr":"Makine başına en yüksek titreşim"},
             "queries":[{"ref":"A","source":"telemetry","entity":"Demo.MachineSignal","filter":"$signal:vibration",
               "series":[{"field":"Value","fn":"max"}],"splitBy":"MachineId","top":12}],
             "fieldConfig":{"defaults":{"unit":"mm/s","decimals":1,"min":0,"max":5,
               "thresholds":[{"value":null,"color":"green"},{"value":2.5,"color":"orange"},{"value":4,"color":"red"}]},
               "overrides":["$names"]},
             "options":{"reduce":"max","mode":"gradient","sort":"desc"}},
           "states":{"type":"statetimeline","title":{"en":"Machine state","tr":"Makine durumu"},
             "description":{"en":"From the Power signal: no power = stopped.","tr":"Güç sinyalinden: güç yok = duruyor."},
             "queries":[{"ref":"A","source":"telemetry","entity":"Demo.MachineSignal","filter":"$signal:power",
               "series":[{"field":"Value","fn":"avg"}],"splitBy":"MachineId","top":12,"bucket":"15m"}],
             "fieldConfig":{"defaults":{"mappings":[
               {"type":"range","to":0.5,"text":{"en":"Stopped","tr":"Duruyor"},"color":"red"},
               {"type":"range","from":0.5,"text":{"en":"Running","tr":"Çalışıyor"},"color":"green"}]},
               "overrides":["$names"]}},
           "alarms":{"type":"alarms","title":{"en":"Open alarms","tr":"Açık alarmlar"},
             "queries":[{"ref":"A","source":"alarms","take":20}],"options":{"compact":true}},
           "help":{"type":"markdown","title":{"en":"About","tr":"Hakkında"},"options":{"content":"**Live** widgets stream new readings (dot in the corner). Pick lines and machines above; every query runs with *your* permissions."}}},
         "layout":{"kind":"grid","sections":[
           {"id":"kpis","items":[{"element":"machines","x":0,"y":0,"w":4,"h":4},{"element":"vibration","x":4,"y":0,"w":4,"h":4},
             {"element":"temperature","x":8,"y":0,"w":4,"h":4},{"element":"load","x":12,"y":0,"w":4,"h":4},
             {"element":"clock","x":16,"y":0,"w":4,"h":4},{"element":"help","x":20,"y":0,"w":4,"h":4}]},
           {"id":"signals","title":{"en":"Signals","tr":"Sinyaller"},"items":[{"element":"trend","x":0,"y":0,"w":16,"h":10},
             {"element":"bars","x":16,"y":0,"w":8,"h":10}]},
           {"id":"states","title":{"en":"States and alarms","tr":"Durumlar ve alarmlar"},"items":[{"element":"states","x":0,"y":0,"w":13,"h":9},
             {"element":"alarms","x":13,"y":0,"w":11,"h":9}]}]},
         "kiosk":{"density":"tv","theme":"dark"}}
        """);
    #endregion

    #region demo:machine-detail
    /// <summary>
    /// "Machine detail": a context dashboard of <c>Demo.Machine</c> — opened for one machine (<c>?this={id}</c>), every query reads that
    /// machine through the variable <c>this</c>: gauge, live object series, latest values and the machine's alarms.
    /// </summary>
    public static string MachineDetail() => """
        {"schema":"keel.dashboard/v1","title":{"en":"Machine detail","tr":"Makine detayı"},"folder":"Plants","tags":["machine"],
         "context":{"entity":"Demo.Machine"},"time":{"from":"now-6h","zone":"business"},
         "elements":{
           "temp":{"type":"gauge","title":{"en":"Temperature","tr":"Sıcaklık"},
             "queries":[{"ref":"A","source":"latest","entity":"Demo.Machine","ids":{"param":"this"},"series":["Temperature"],"live":{"mode":"last"}}],
             "fieldConfig":{"defaults":{"decimals":1,"min":0,"max":200,"thresholds":[{"value":null,"color":"green"},{"value":90,"color":"orange"},{"value":190,"color":"red"}]}}},
           "series":{"type":"timeseries","title":{"en":"Temperature and vibration","tr":"Sıcaklık ve titreşim"},
             "queries":[{"ref":"A","source":"objectSeries","entity":"Demo.Machine","id":{"param":"this"},
               "series":[{"field":"Temperature","fn":"avg"},{"field":"Vibration","fn":"max"}],"bucket":"5m","live":{"mode":"window"}}],
             "options":{"legend":{"mode":"table","placement":"bottom","calcs":["last","min","max"]}}},
           "latest":{"type":"table","title":{"en":"Latest values","tr":"Son değerler"},
             "queries":[{"ref":"A","source":"latest","entity":"Demo.Machine","ids":{"param":"this"},"series":["Temperature","Vibration","Power"]}],
             "fieldConfig":{"defaults":{"decimals":1}},"options":{"columns":["Temperature","Vibration","Power"]}},
           "alarms":{"type":"alarms","title":{"en":"Alarms of this machine","tr":"Bu makinenin alarmları"},
             "queries":[{"ref":"A","source":"alarms","state":"all","entity":"Demo.Machine","ids":{"param":"this"},"take":20}],"options":{"compact":true}}},
         "layout":{"kind":"grid","sections":[{"id":"main","items":[{"element":"temp","x":0,"y":0,"w":6,"h":10},
           {"element":"series","x":6,"y":0,"w":18,"h":10},{"element":"latest","x":0,"y":10,"w":10,"h":5},{"element":"alarms","x":10,"y":10,"w":14,"h":8}]}]}}
        """;
    #endregion

    #region demo:personal
    /// <summary>A personal dashboard of the manager persona: her own Welder watch, visible to nobody else (not even administrators).</summary>
    public static string ManagerWatch() => Fill("""
        {"schema":"keel.dashboard/v1","title":{"en":"My welder watch","tr":"Kaynak makinelerim"},"tags":["personal"],
         "time":{"from":"now-12h"},
         "elements":{
           "welders":{"type":"timeseries","title":{"en":"Welder temperatures","tr":"Kaynak makinesi sıcaklıkları"},
             "queries":[{"ref":"A","source":"telemetry","entity":"Demo.MachineSignal",
               "filter":{"and":[{"field":"Signal","op":"eq","value":"temperature"},
                 {"field":"MachineId","op":"in","values":["$machine:2","$machine:3"]}]},
               "series":[{"field":"Value","fn":"avg"}],"splitBy":"MachineId","top":12}],
             "fieldConfig":{"defaults":{"unit":"Cel","decimals":1},"overrides":["$names"]}}},
         "layout":{"kind":"grid","sections":[{"id":"main","items":[{"element":"welders","x":0,"y":0,"w":24,"h":10}]}]}}
        """);
    #endregion
}
