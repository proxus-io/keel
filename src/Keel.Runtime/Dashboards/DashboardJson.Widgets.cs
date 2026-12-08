using System.Text.Json;
using Keel.Runtime.Json;

namespace Keel.Runtime.Dashboards;

/// <summary>Widgets, queries and field config of the strict dashboard reader.</summary>
public static partial class DashboardJson
{
    private static DashboardWidget ReadWidget(ref Utf8JsonReader r, string path, Source source)
    {
        StartObject(ref r, path);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? type = null, options = null;
        LocalText? title = null, description = null;
        List<WidgetQuery>? queries = null;
        WidgetTime? time = null;
        FieldConfig? fieldConfig = null;
        List<DashboardLink>? links = null;
        bool? crossFilter = null;
        List<WidgetTransformation>? transformations = null;
        while (NextProperty(ref r, path, seen, out var name, out var p))
        {
            switch (name)
            {
                case "type": type = Str(ref r, p); break;
                case "title": title = Local(ref r, p); break;
                case "description": description = Local(ref r, p); break;
                case "queries":
                    queries = [];
                    var index = -1;
                    while (NextItem(ref r, p, ref index, DashboardRules.MaxQueries, out var item)) queries.Add(ReadQuery(ref r, item, source));
                    break;
                case "time": time = ReadWidgetTime(ref r, p); break;
                case "fieldConfig": fieldConfig = ReadFieldConfig(ref r, p); break;
                case "options": options = Raw(ref r, p, source, DashboardRules.MaxOptionsBytes); break;
                case "links": links = ReadLinks(ref r, p); break;
                case "crossFilter": crossFilter = Bool(ref r, p); break;
                case "transformations": transformations = ReadTransformations(ref r, p); break;
                default: throw Unknown(name, path);
            }
        }
        return new DashboardWidget
        {
            Type = type ?? throw Bad("'type' is required.", path), Title = title, Description = description, Queries = queries, Time = time,
            FieldConfig = fieldConfig, Options = options, Links = links, CrossFilter = crossFilter,
            Transformations = transformations,
        };
    }

    private static readonly string[] SeriesFunctions = ["avg", "min", "max", "sum", "count", "last"];
    private static readonly string[] AggregateFunctions = ["count", "sum", "avg", "min", "max"];

    private static WidgetQuery ReadQuery(ref Utf8JsonReader r, string path, Source source)
    {
        StartObject(ref r, path);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? reference = null, kind = null, entity = null, filter = null, timeField = null, groupBy = null, splitBy = null, bucket = null;
        string? within = null, state = null, severity = null, expression = null, unit = null;
        LocalText? display = null;
        bool? hidden = null, compare = null;
        int? take = null, top = null;
        List<QueryAggregate>? aggregates = null;
        List<string>? select = null, seriesNames = null;
        List<QuerySort>? sort = null;
        List<SeriesSpec>? series = null;
        IdsRef? ids = null, id = null;
        LiveSpec? live = null;
        while (NextProperty(ref r, path, seen, out var name, out var p))
        {
            switch (name)
            {
                case "ref": reference = Str(ref r, p); break;
                case "hidden": hidden = Bool(ref r, p); break;
                case "source": kind = Str(ref r, p); break;
                case "entity": entity = Str(ref r, p); break;
                case "filter": filter = Raw(ref r, p, source, DashboardRules.MaxCriteriaBytes); break;
                case "timeField": timeField = Str(ref r, p); break;
                case "groupBy": groupBy = Str(ref r, p); break;
                case "aggregates": aggregates = ReadAggregates(ref r, p); break;
                case "select": select = StrList(ref r, p, JsonLimits.MaxSelect); break;
                case "sort": sort = ReadSort(ref r, p); break;
                case "take": take = Int(ref r, p); break;
                case "compare": compare = Bool(ref r, p); break;
                case "series":
                    // Telemetry / object series: [{field, fn}]; latest values: [name].
                    JsonReading.Expect(ref r, JsonTokenType.StartArray, p, "an array");
                    var peek = r;
                    JsonReading.Next(ref peek, p);
                    if (peek.TokenType is JsonTokenType.String or JsonTokenType.EndArray) seriesNames = StrList(ref r, p, DashboardRules.MaxSeries);
                    else series = ReadSeries(ref r, p);
                    break;
                case "splitBy": splitBy = Str(ref r, p); break;
                case "top": top = Int(ref r, p); break;
                case "bucket": bucket = Str(ref r, p); break;
                case "live": live = ReadLive(ref r, p); break;
                case "ids": ids = ReadIds(ref r, p, single: false); break;
                case "id": id = ReadIds(ref r, p, single: true); break;
                case "within": within = OneOf(ref r, p, "15m", "1h", "24h", "7d", "30d"); break;
                case "state": state = OneOf(ref r, p, "active", "unacknowledged", "all"); break;
                case "minSeverity": severity = OneOf(ref r, p, "info", "warning", "critical"); break;
                case "expression": expression = Str(ref r, p); break;
                case "name": display = Local(ref r, p); break;
                case "unit": unit = Str(ref r, p); break;
                default: throw Unknown(name, path);
            }
        }
        if (reference is null) throw Bad("'ref' is required.", path);
        void Only(params string[] allowed)
        {
            foreach (var s in seen)
                if (Array.IndexOf(allowed, s) < 0 && s is not ("ref" or "hidden" or "source")) throw Unknown(s, path);
        }
        string Entity() => entity ?? throw Bad("'entity' is required.", path);
        switch (kind)
        {
            case "entity":
                Only("entity", "filter", "timeField", "groupBy", "aggregates", "select", "sort", "take", "compare");
                return new EntityQuery
                {
                    Ref = reference, Hidden = hidden, Entity = Entity(), Filter = filter, TimeField = timeField, GroupBy = groupBy,
                    Aggregates = aggregates, Select = select, Sort = sort, Take = take, Compare = compare,
                };
            case "telemetry":
                Only("entity", "filter", "series", "splitBy", "top", "bucket", "live");
                return new TelemetryQuery
                {
                    Ref = reference, Hidden = hidden, Entity = Entity(), Filter = filter, Series = series ?? throw Bad("'series' must be [{field, fn}].", path),
                    SplitBy = splitBy, Top = top, Bucket = bucket, Live = live,
                };
            case "latest":
                Only("entity", "ids", "series", "within", "live");
                if (series is not null) throw Bad("'series' must be an array of series names.", path + ".series");
                if (live is not null && live.Mode != "last") throw Bad("Latest values stream in mode \"last\" only.", path + ".live.mode");
                return new LatestQuery
                {
                    Ref = reference, Hidden = hidden, Entity = Entity(), Ids = ids ?? throw Bad("'ids' is required.", path), Series = seriesNames,
                    Within = within, Live = live,
                };
            case "objectSeries":
                Only("entity", "id", "series", "bucket", "live");
                return new ObjectSeriesQuery
                {
                    Ref = reference, Hidden = hidden, Entity = Entity(), Id = id ?? throw Bad("'id' is required.", path),
                    Series = series ?? throw Bad("'series' must be [{field, fn}].", path), Bucket = bucket, Live = live,
                };
            case "alarms":
                Only("state", "minSeverity", "entity", "ids", "take");
                return new AlarmQuery { Ref = reference, Hidden = hidden, State = state, MinSeverity = severity, Entity = entity, Ids = ids, Take = take };
            case "expression":
                Only("expression", "name", "unit");
                return new ExpressionQuery
                {
                    Ref = reference, Hidden = hidden, Expression = expression ?? throw Bad("'expression' is required.", path), Name = display, Unit = unit,
                };
            default:
                throw Bad("'source' must be entity, telemetry, latest, objectSeries, alarms or expression.", path + ".source");
        }
    }

    private static List<QueryAggregate> ReadAggregates(ref Utf8JsonReader r, string path)
    {
        var list = new List<QueryAggregate>();
        var index = -1;
        while (NextItem(ref r, path, ref index, JsonLimits.MaxAggregates, out var item))
        {
            StartObject(ref r, item);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            string? field = null, fn = null;
            while (NextProperty(ref r, item, seen, out var name, out var p))
            {
                switch (name)
                {
                    case "field": field = Str(ref r, p); break;
                    case "fn": fn = OneOf(ref r, p, AggregateFunctions); break;
                    default: throw Unknown(name, item);
                }
            }
            if (fn is null) throw Bad("'fn' is required.", item);
            if (field is null && fn != "count") throw Bad($"'{fn}' needs a 'field'.", item);
            list.Add(new QueryAggregate(field, fn));
        }
        return list;
    }

    private static List<QuerySort> ReadSort(ref Utf8JsonReader r, string path)
    {
        var list = new List<QuerySort>();
        var index = -1;
        while (NextItem(ref r, path, ref index, JsonLimits.MaxSortSpecs, out var item))
        {
            StartObject(ref r, item);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            string? field = null;
            bool? desc = null;
            while (NextProperty(ref r, item, seen, out var name, out var p))
            {
                switch (name)
                {
                    case "field": field = Str(ref r, p); break;
                    case "desc": desc = Bool(ref r, p); break;
                    default: throw Unknown(name, item);
                }
            }
            list.Add(new QuerySort(field ?? throw Bad("'field' is required.", item), desc));
        }
        return list;
    }

    private static List<SeriesSpec> ReadSeries(ref Utf8JsonReader r, string path)
    {
        var list = new List<SeriesSpec>();
        var index = -1;
        while (NextItem(ref r, path, ref index, DashboardRules.MaxSeries, out var item))
        {
            StartObject(ref r, item);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            string? field = null, fn = null;
            while (NextProperty(ref r, item, seen, out var name, out var p))
            {
                switch (name)
                {
                    case "field": field = Str(ref r, p); break;
                    case "fn": fn = OneOf(ref r, p, SeriesFunctions); break;
                    default: throw Unknown(name, item);
                }
            }
            if (field is null || fn is null) throw Bad("'field' and 'fn' are required.", item);
            list.Add(new SeriesSpec(field, fn));
        }
        if (list.Count == 0) throw Bad("At least one series.", path);
        return list;
    }

    private static LiveSpec ReadLive(ref Utf8JsonReader r, string path)
    {
        StartObject(ref r, path);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? mode = null;
        double? maxHz = null;
        while (NextProperty(ref r, path, seen, out var name, out var p))
        {
            switch (name)
            {
                case "mode": mode = OneOf(ref r, p, "last", "window"); break;
                case "maxHz": maxHz = Num(ref r, p); break;
                default: throw Unknown(name, path);
            }
        }
        return new LiveSpec(mode ?? throw Bad("'mode' is required.", path), maxHz);
    }

    /// <summary>Literal ids (an array; one string for <paramref name="single"/>) or <c>{"param":"name"}</c>.</summary>
    private static IdsRef ReadIds(ref Utf8JsonReader r, string path, bool single)
    {
        if (r.TokenType == JsonTokenType.StartObject)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            string? param = null;
            while (NextProperty(ref r, path, seen, out var name, out var p))
            {
                if (name != "param") throw Unknown(name, path);
                param = Str(ref r, p);
            }
            return new IdsRef(null, param ?? throw Bad("'param' is required.", path));
        }
        if (single) return new IdsRef([Str(ref r, path)], null);
        return new IdsRef(StrList(ref r, path, DashboardRules.MaxIds), null);
    }

    private static FieldConfig ReadFieldConfig(ref Utf8JsonReader r, string path)
    {
        StartObject(ref r, path);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        FieldDefaults? defaults = null;
        List<FieldOverride>? overrides = null;
        while (NextProperty(ref r, path, seen, out var name, out var p))
        {
            switch (name)
            {
                case "defaults": defaults = ReadDefaults(ref r, p); break;
                case "overrides":
                    overrides = [];
                    var index = -1;
                    while (NextItem(ref r, p, ref index, DashboardRules.MaxOverrides, out var item)) overrides.Add(ReadOverride(ref r, item));
                    break;
                default: throw Unknown(name, path);
            }
        }
        return new FieldConfig(defaults, overrides);
    }

    private static FieldOverride ReadOverride(ref Utf8JsonReader r, string path)
    {
        StartObject(ref r, path);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        FieldMatch? match = null;
        FieldDefaults? set = null;
        while (NextProperty(ref r, path, seen, out var name, out var p))
        {
            switch (name)
            {
                case "match":
                    StartObject(ref r, p);
                    var matchSeen = new HashSet<string>(StringComparer.Ordinal);
                    string? reference = null, field = null, series = null;
                    while (NextProperty(ref r, p, matchSeen, out var key, out var q))
                    {
                        switch (key)
                        {
                            case "ref": reference = Str(ref r, q); break;
                            case "field": field = Str(ref r, q); break;
                            case "series": series = Str(ref r, q); break;
                            default: throw Unknown(key, p);
                        }
                    }
                    match = new FieldMatch(reference, field, series);
                    break;
                case "set": set = ReadDefaults(ref r, p); break;
                default: throw Unknown(name, path);
            }
        }
        if (match is null || set is null) throw Bad("'match' and 'set' are required.", path);
        return new FieldOverride(match, set);
    }

    private static FieldDefaults ReadDefaults(ref Utf8JsonReader r, string path)
    {
        StartObject(ref r, path);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var d = new FieldDefaults();
        while (NextProperty(ref r, path, seen, out var name, out var p))
        {
            d = name switch
            {
                "displayName" => d with { DisplayName = Local(ref r, p) },
                "unit" => d with { Unit = Str(ref r, p) },
                "decimals" => d with { Decimals = Int(ref r, p) },
                "min" => d with { Min = Num(ref r, p) },
                "max" => d with { Max = Num(ref r, p) },
                "thresholds" => d with { Thresholds = ReadThresholds(ref r, p) },
                "thresholdsStyle" => d with { ThresholdsStyle = OneOf(ref r, p, "off", "line", "area") },
                "mappings" => d with { Mappings = ReadMappings(ref r, p) },
                "color" => d with { Color = ReadColor(ref r, p) },
                "noValue" => d with { NoValue = Str(ref r, p) },
                "axisPlacement" => d with { AxisPlacement = OneOf(ref r, p, "left", "right", "hidden") },
                "axisSoftMin" => d with { AxisSoftMin = Num(ref r, p) },
                "axisSoftMax" => d with { AxisSoftMax = Num(ref r, p) },
                _ => throw Unknown(name, path),
            };
        }
        return d;
    }

    private static List<Threshold> ReadThresholds(ref Utf8JsonReader r, string path)
    {
        var list = new List<Threshold>();
        var index = -1;
        while (NextItem(ref r, path, ref index, DashboardRules.MaxThresholds, out var item))
        {
            StartObject(ref r, item);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            double? value = null;
            string? color = null;
            while (NextProperty(ref r, item, seen, out var name, out var p))
            {
                switch (name)
                {
                    case "value": value = NumOrNull(ref r, p); break;
                    case "color": color = Str(ref r, p); break;
                    default: throw Unknown(name, item);
                }
            }
            if (!seen.Contains("value") || color is null) throw Bad("'value' and 'color' are required.", item);
            list.Add(new Threshold(value, color));
        }
        return list;
    }

    private static List<ValueMapping> ReadMappings(ref Utf8JsonReader r, string path)
    {
        var list = new List<ValueMapping>();
        var index = -1;
        while (NextItem(ref r, path, ref index, DashboardRules.MaxMappings, out var item))
        {
            StartObject(ref r, item);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            string? type = null, value = null, color = null;
            double? from = null, to = null;
            LocalText? text = null;
            while (NextProperty(ref r, item, seen, out var name, out var p))
            {
                switch (name)
                {
                    case "type": type = OneOf(ref r, p, "value", "range"); break;
                    case "value": value = Str(ref r, p); break;
                    case "from": from = Num(ref r, p); break;
                    case "to": to = Num(ref r, p); break;
                    case "text": text = Local(ref r, p); break;
                    case "color": color = Str(ref r, p); break;
                    default: throw Unknown(name, item);
                }
            }
            if (type == "value" && (value is null || from is not null || to is not null)) throw Bad("A value mapping has 'value' (no 'from' / 'to').", item);
            if (type == "range" && value is not null) throw Bad("A range mapping has 'from' / 'to' (no 'value').", item);
            list.Add(new ValueMapping(type ?? throw Bad("'type' is required.", item), value, from, to, text, color));
        }
        return list;
    }

    private static ColorSpec ReadColor(ref Utf8JsonReader r, string path)
    {
        StartObject(ref r, path);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? mode = null, fixedColor = null;
        while (NextProperty(ref r, path, seen, out var name, out var p))
        {
            switch (name)
            {
                case "mode": mode = OneOf(ref r, p, "palette", "fixed", "thresholds"); break;
                case "fixed": fixedColor = Str(ref r, p); break;
                default: throw Unknown(name, path);
            }
        }
        return new ColorSpec(mode ?? throw Bad("'mode' is required.", path), fixedColor);
    }
}
