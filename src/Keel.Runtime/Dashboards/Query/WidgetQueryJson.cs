using System.Text.Json;
using static Keel.Runtime.Dashboards.Query.DashboardQueryJson;

namespace Keel.Runtime.Dashboards.Query;

/// <summary>
/// Strict reader of one widget query (doc.ts <c>WidgetQuery</c>): the properties allowed for its <c>source</c>, typed and bounded.
/// Field names, criteria and aggregates are validated later by the query APIs the query runs through (same messages as those APIs).
/// </summary>
public static class WidgetQueryJson
{
    private static readonly string[] Functions = ["count", "sum", "avg", "min", "max"];
    private static readonly string[] SeriesFunctions = ["avg", "min", "max", "sum", "count", "last"];
    private static readonly string[] Windows = ["15m", "1h", "24h", "7d", "30d"];
    private static readonly string[] AlarmStates = ["active", "unacknowledged", "all"];
    private static readonly string[] Severities = ["info", "warning", "critical"];

    /// <summary>The error of an expression query sent to the query endpoint (they are evaluated in the browser over their operand queries).</summary>
    public const string ExpressionMessage = "Expression queries are evaluated in the browser; send their operand queries instead.";

    public static WidgetQuery Parse(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) throw new KeelQueryException("A query must be an object.");
        if (!e.TryGetProperty("source", out var s) || s.ValueKind != JsonValueKind.String)
            throw new KeelQueryException("'source' must be entity, telemetry, latest, objectSeries or alarms.");
        var source = s.GetString() switch
        {
            "entity" => WidgetQuerySource.Entity,
            "telemetry" => WidgetQuerySource.Telemetry,
            "latest" => WidgetQuerySource.Latest,
            "objectSeries" => WidgetQuerySource.ObjectSeries,
            "alarms" => WidgetQuerySource.Alarms,
            "expression" => throw new KeelQueryException(ExpressionMessage),
            _ => throw new KeelQueryException("'source' must be entity, telemetry, latest, objectSeries or alarms."),
        };
        var q = new WidgetQuery { Source = source, Ref = "" };
        foreach (var p in Properties(e, "query"))
        {
            var v = p.Value;
            q = (p.Name, source) switch
            {
                ("source", _) => q,
                ("ref", _) => q with { Ref = String(v, "ref", DashboardQueryLimits.MaxNameLength) },
                ("hidden", _) => Bool(v, "hidden") ? q : q, // display-only (the query still runs: other queries may reference it)
                ("entity", _) => q with { Entity = OptionalString(v, "entity") },
                ("filter", WidgetQuerySource.Entity or WidgetQuerySource.Telemetry) => q with { Filter = v.ValueKind == JsonValueKind.Null ? null : v },
                ("timeField", WidgetQuerySource.Entity) => q with { TimeField = OptionalString(v, "timeField") },
                ("groupBy", WidgetQuerySource.Entity) => q with { GroupBy = OptionalString(v, "groupBy") },
                ("aggregates", WidgetQuerySource.Entity) => q with { Aggregates = Specs(v, "aggregates", Functions, fieldRequired: false, 32) },
                ("select", WidgetQuerySource.Entity) => q with { Select = v.ValueKind == JsonValueKind.Null ? null : Strings(v, "select", 256) },
                ("sort", WidgetQuerySource.Entity) => q with { Sort = Sorts(v) },
                ("take", WidgetQuerySource.Entity) => q with { Take = Int(v, "take", 1, DashboardQueryLimits.MaxRows) },
                ("take", WidgetQuerySource.Alarms) => q with { Take = Int(v, "take", 1, DashboardQueryLimits.MaxAlarms) },
                ("compare", WidgetQuerySource.Entity) => q with { Compare = Bool(v, "compare") },
                ("series", WidgetQuerySource.Telemetry or WidgetQuerySource.ObjectSeries) =>
                    q with { Series = Specs(v, "series", SeriesFunctions, fieldRequired: true, Telemetry.SeriesRequest.MaxSeries) },
                ("series", WidgetQuerySource.Latest) =>
                    q with { SeriesNames = v.ValueKind == JsonValueKind.Null ? null : Strings(v, "series", Telemetry.SeriesRequest.MaxSeries) },
                ("splitBy", WidgetQuerySource.Telemetry) => q with { SplitBy = OptionalString(v, "splitBy") },
                ("top", WidgetQuerySource.Telemetry) => q with { Top = Int(v, "top", 1, Telemetry.SeriesRequest.MaxTop) },
                ("bucket", WidgetQuerySource.Telemetry or WidgetQuerySource.ObjectSeries) => q with { Bucket = OptionalString(v, "bucket", 32) },
                ("live", WidgetQuerySource.Telemetry or WidgetQuerySource.ObjectSeries or WidgetQuerySource.Latest) => q with { LiveMode = Live(v) },
                ("ids", WidgetQuerySource.Latest or WidgetQuerySource.Alarms) => q with { Ids = Ids(v, "ids", many: true) },
                ("id", WidgetQuerySource.ObjectSeries) => q with { Ids = Ids(v, "id", many: false) },
                ("within", WidgetQuerySource.Latest) => q with { Within = OneOf(v, "within", Windows) },
                ("state", WidgetQuerySource.Alarms) => q with { State = OneOf(v, "state", AlarmStates) },
                ("minSeverity", WidgetQuerySource.Alarms) => q with { MinSeverity = OneOf(v, "minSeverity", Severities) },
                _ => throw Unknown(p.Name),
            };
        }
        if (q.Ref.Length == 0) throw new KeelQueryException("'ref' is required.");
        if (source != WidgetQuerySource.Alarms && q.Entity is null) throw new KeelQueryException("'entity' is required.");
        if (source is WidgetQuerySource.Telemetry or WidgetQuerySource.ObjectSeries && q.Series.Count == 0)
            throw new KeelQueryException("'series' needs at least one entry.");
        if (source is WidgetQuerySource.Latest or WidgetQuerySource.ObjectSeries && q.Ids is null)
            throw new KeelQueryException(source == WidgetQuerySource.Latest ? "'ids' is required." : "'id' is required.");
        return q;
    }

    private static string? OneOf(JsonElement v, string name, string[] allowed)
    {
        if (v.ValueKind == JsonValueKind.Null) return null;
        var s = v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        return s is not null && Array.IndexOf(allowed, s) >= 0 ? s : throw new KeelQueryException($"'{name}' must be one of {string.Join(", ", allowed)}.");
    }

    private static string? Live(JsonElement v)
    {
        if (v.ValueKind == JsonValueKind.Null) return null;
        string? mode = null;
        foreach (var p in Properties(v, "live"))
        {
            switch (p.Name)
            {
                case "mode": mode = OneOf(p.Value, "live.mode", ["last", "window"]); break;
                case "maxHz": _ = p.Value.ValueKind == JsonValueKind.Number ? 0 : throw new KeelQueryException("'live.maxHz' must be a number."); break;
                default: throw Unknown(p.Name);
            }
        }
        return mode ?? throw new KeelQueryException("'live.mode' is required.");
    }

    private static List<string> Strings(JsonElement v, string name, int max)
    {
        if (v.ValueKind != JsonValueKind.Array) throw new KeelQueryException($"'{name}' must be an array of names.");
        var list = new List<string>();
        foreach (var x in v.EnumerateArray())
        {
            if (list.Count == max) throw new KeelQueryException($"At most {max} entries in '{name}'.");
            list.Add(String(x, name));
        }
        return list;
    }

    private static List<WidgetAggregate> Specs(JsonElement v, string name, string[] functions, bool fieldRequired, int max)
    {
        if (v.ValueKind == JsonValueKind.Null) return [];
        if (v.ValueKind != JsonValueKind.Array) throw new KeelQueryException($"'{name}' must be an array.");
        var list = new List<WidgetAggregate>();
        foreach (var x in v.EnumerateArray())
        {
            if (list.Count == max) throw new KeelQueryException($"At most {max} entries in '{name}'.");
            string? field = null, fn = null;
            foreach (var p in Properties(x, name + "[]"))
            {
                switch (p.Name)
                {
                    case "field": field = OptionalString(p.Value, name + "[].field"); break;
                    case "fn": fn = OneOf(p.Value, name + "[].fn", functions); break;
                    default: throw Unknown(p.Name);
                }
            }
            if (fn is null || (field is null && (fieldRequired || fn != "count")))
                throw new KeelQueryException($"Every entry of '{name}' needs 'fn' and a 'field'{(fieldRequired ? "" : " (except count)")}.");
            list.Add(new WidgetAggregate(field, fn));
        }
        return list;
    }

    private static List<WidgetSort> Sorts(JsonElement v)
    {
        if (v.ValueKind == JsonValueKind.Null) return [];
        if (v.ValueKind != JsonValueKind.Array) throw new KeelQueryException("'sort' must be an array.");
        var list = new List<WidgetSort>();
        foreach (var x in v.EnumerateArray())
        {
            if (list.Count == Json.JsonLimits.MaxSortSpecs) throw new KeelQueryException($"At most {Json.JsonLimits.MaxSortSpecs} sort entries.");
            string? field = null;
            var desc = false;
            foreach (var p in Properties(x, "sort[]"))
            {
                switch (p.Name)
                {
                    case "field": field = String(p.Value, "sort[].field"); break;
                    case "desc": desc = Bool(p.Value, "sort[].desc"); break;
                    default: throw Unknown(p.Name);
                }
            }
            list.Add(new WidgetSort(field ?? throw new KeelQueryException("Every sort entry needs 'field'."), desc));
        }
        return list;
    }

    private static WidgetIds? Ids(JsonElement v, string name, bool many)
    {
        if (v.ValueKind == JsonValueKind.Null) return null;
        if (v.ValueKind == JsonValueKind.Object)
        {
            string? param = null;
            foreach (var p in Properties(v, name))
            {
                if (p.Name != "param") throw Unknown(p.Name);
                param = String(p.Value, name + ".param", DashboardQueryLimits.MaxNameLength);
            }
            return new WidgetIds([], param ?? throw new KeelQueryException($"'{name}.param' is required."));
        }
        if (!many)
            return v.ValueKind == JsonValueKind.String && v.TryGetGuid(out var one) ? new WidgetIds([one], null)
                : throw new KeelQueryException($"'{name}' must be an object id or a variable reference.");
        if (v.ValueKind != JsonValueKind.Array) throw new KeelQueryException($"'{name}' must be an array of object ids or a variable reference.");
        var ids = new List<Guid>();
        foreach (var x in v.EnumerateArray())
        {
            if (x.ValueKind != JsonValueKind.String || !x.TryGetGuid(out var g)) throw new KeelQueryException($"'{name}' must be an array of object ids.");
            if (ids.Count == DashboardQueryLimits.MaxVariableValues) throw new KeelQueryException($"At most {DashboardQueryLimits.MaxVariableValues} ids.");
            ids.Add(g);
        }
        return new WidgetIds(ids, null);
    }
}
