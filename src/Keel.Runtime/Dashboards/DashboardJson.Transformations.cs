using System.Text.Json;

namespace Keel.Runtime.Dashboards;

/// <summary>Widget transformations (doc.ts <c>Transformation</c>) of the strict dashboard reader and the canonical writer.</summary>
public static partial class DashboardJson
{
    /// <summary>Aggregates of groupBy / pivot transformations.</summary>
    public static readonly string[] TransformFunctions = ["count", "sum", "avg", "min", "max", "first", "last"];

    /// <summary>Calcs of reduce transformations (<c>ReduceCalc</c> of the renderer).</summary>
    public static readonly string[] ReduceCalcs = ["last", "lastNotNull", "first", "min", "max", "mean", "sum", "count", "delta", "range"];

    private const string TransformKinds = "calculateField, filterRows, organize, sortBy, limit, groupBy, join, reduce or pivot";

    private static List<WidgetTransformation> ReadTransformations(ref Utf8JsonReader r, string path)
    {
        var list = new List<WidgetTransformation>();
        var index = -1;
        while (NextItem(ref r, path, ref index, DashboardRules.MaxTransformations, out var item)) list.Add(ReadTransformation(ref r, item));
        return list;
    }

    private static WidgetTransformation ReadTransformation(ref Utf8JsonReader r, string path)
    {
        StartObject(ref r, path);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? kind = null, reference = null, expression = null, alias = null, unit = null, field = null, on = null, mode = null;
        string? row = null, column = null, value = null, fn = null;
        bool? disabled = null, replace = null, desc = null;
        int? count = null;
        List<string>? exclude = null, order = null, by = null, calcs = null;
        List<KeyValuePair<string, LocalText>>? rename = null;
        List<TransformAggregate>? aggregates = null;
        while (NextProperty(ref r, path, seen, out var name, out var p))
        {
            switch (name)
            {
                case "kind": kind = Str(ref r, p); break;
                case "disabled": disabled = Bool(ref r, p); break;
                case "ref": reference = Str(ref r, p); break;
                case "expression": expression = Str(ref r, p); break;
                case "alias": alias = Str(ref r, p); break;
                case "unit": unit = Str(ref r, p); break;
                case "replace": replace = Bool(ref r, p); break;
                case "exclude": exclude = StrList(ref r, p, DashboardRules.MaxOrganizeFields); break;
                case "rename": rename = ReadRename(ref r, p); break;
                case "order": order = StrList(ref r, p, DashboardRules.MaxOrganizeFields); break;
                case "field": field = Str(ref r, p); break;
                case "desc": desc = Bool(ref r, p); break;
                case "count": count = Int(ref r, p); break;
                case "by": by = StrList(ref r, p, DashboardRules.MaxGroupBy); break;
                case "aggregates": aggregates = ReadTransformAggregates(ref r, p); break;
                case "on": on = Str(ref r, p); break;
                case "mode": mode = OneOf(ref r, p, "inner", "outer"); break;
                case "calcs":
                    calcs = StrList(ref r, p, DashboardRules.MaxReduceCalcs);
                    for (var i = 0; i < calcs.Count; i++)
                        if (Array.IndexOf(ReduceCalcs, calcs[i]) < 0) throw Bad($"Expected one of {string.Join(", ", ReduceCalcs)}.", $"{p}[{i}]");
                    break;
                case "row": row = Str(ref r, p); break;
                case "column": column = Str(ref r, p); break;
                case "value": value = Str(ref r, p); break;
                case "fn": fn = OneOf(ref r, p, TransformFunctions); break;
                default: throw Unknown(name, path);
            }
        }
        void Only(params string[] allowed)
        {
            foreach (var s in seen)
                if (Array.IndexOf(allowed, s) < 0 && s is not ("kind" or "disabled")) throw Unknown(s, path);
        }
        string Required(string? v, string name) => v ?? throw Bad($"'{name}' is required.", path);
        switch (kind)
        {
            case "calculateField":
                Only("expression", "alias", "unit", "ref", "replace");
                return new CalculateFieldTransformation
                {
                    Disabled = disabled, Expression = Required(expression, "expression"), Alias = Required(alias, "alias"), Unit = unit, Ref = reference,
                    Replace = replace,
                };
            case "filterRows":
                Only("expression", "ref");
                return new FilterRowsTransformation { Disabled = disabled, Expression = Required(expression, "expression"), Ref = reference };
            case "organize":
                Only("exclude", "rename", "order", "ref");
                return new OrganizeTransformation { Disabled = disabled, Exclude = exclude, Rename = rename, Order = order, Ref = reference };
            case "sortBy":
                Only("field", "desc", "ref");
                return new SortByTransformation { Disabled = disabled, Field = Required(field, "field"), Desc = desc, Ref = reference };
            case "limit":
                Only("count", "ref");
                return new LimitTransformation { Disabled = disabled, Count = count ?? throw Bad("'count' is required.", path), Ref = reference };
            case "groupBy":
                Only("by", "aggregates", "ref");
                return new GroupByTransformation
                {
                    Disabled = disabled, By = by ?? throw Bad("'by' is required.", path), Aggregates = aggregates ?? throw Bad("'aggregates' is required.", path),
                    Ref = reference,
                };
            case "join":
                Only("on", "mode");
                return new JoinTransformation { Disabled = disabled, On = on, Mode = mode };
            case "reduce":
                Only("calcs");
                return new ReduceTransformation { Disabled = disabled, Calcs = calcs ?? throw Bad("'calcs' is required.", path) };
            case "pivot":
                Only("row", "column", "value", "fn", "ref");
                return new PivotTransformation
                {
                    Disabled = disabled, Row = Required(row, "row"), Column = Required(column, "column"), Value = Required(value, "value"), Fn = fn,
                    Ref = reference,
                };
            default:
                throw Bad($"'kind' must be {TransformKinds}.", path + ".kind");
        }
    }

    private static List<KeyValuePair<string, LocalText>> ReadRename(ref Utf8JsonReader r, string path)
    {
        StartObject(ref r, path);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<KeyValuePair<string, LocalText>>();
        while (NextProperty(ref r, path, seen, out var field, out var p))
        {
            if (list.Count >= DashboardRules.MaxOrganizeFields) throw Bad($"At most {DashboardRules.MaxOrganizeFields} entries.", path);
            list.Add(new(field, Local(ref r, p)));
        }
        return list;
    }

    private static List<TransformAggregate> ReadTransformAggregates(ref Utf8JsonReader r, string path)
    {
        var list = new List<TransformAggregate>();
        var index = -1;
        while (NextItem(ref r, path, ref index, DashboardRules.MaxTransformAggregates, out var item))
        {
            StartObject(ref r, item);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            string? field = null, fn = null;
            while (NextProperty(ref r, item, seen, out var name, out var p))
            {
                switch (name)
                {
                    case "field": field = Str(ref r, p); break;
                    case "fn": fn = OneOf(ref r, p, TransformFunctions); break;
                    default: throw Unknown(name, item);
                }
            }
            if (field is null || fn is null) throw Bad("'field' and 'fn' are required.", item);
            list.Add(new TransformAggregate(field, fn));
        }
        return list;
    }

    /// <summary>Writes the transformations: <c>kind</c>, the kind's members in contract order (doc.ts), then <c>disabled</c>.</summary>
    private static void WriteTransformations(Utf8JsonWriter w, IReadOnlyList<WidgetTransformation>? transformations)
    {
        if (transformations is null) return;
        w.WriteStartArray("transformations");
        foreach (var t in transformations)
        {
            w.WriteStartObject();
            w.WriteString("kind", t.Kind);
            switch (t)
            {
                case CalculateFieldTransformation c:
                    w.WriteString("expression", c.Expression);
                    w.WriteString("alias", c.Alias);
                    if (c.Unit is not null) w.WriteString("unit", c.Unit);
                    Ref(w, c.Ref);
                    Bool(w, "replace", c.Replace);
                    break;
                case FilterRowsTransformation f:
                    w.WriteString("expression", f.Expression);
                    Ref(w, f.Ref);
                    break;
                case OrganizeTransformation o:
                    Strings(w, "exclude", o.Exclude);
                    if (o.Rename is { } rename)
                    {
                        w.WriteStartObject("rename");
                        foreach (var (field, text) in rename) Local(w, field, text);
                        w.WriteEndObject();
                    }
                    Strings(w, "order", o.Order);
                    Ref(w, o.Ref);
                    break;
                case SortByTransformation s:
                    w.WriteString("field", s.Field);
                    Bool(w, "desc", s.Desc);
                    Ref(w, s.Ref);
                    break;
                case LimitTransformation l:
                    w.WriteNumber("count", l.Count);
                    Ref(w, l.Ref);
                    break;
                case GroupByTransformation g:
                    Strings(w, "by", g.By);
                    w.WriteStartArray("aggregates");
                    foreach (var a in g.Aggregates)
                    {
                        w.WriteStartObject();
                        w.WriteString("field", a.Field);
                        w.WriteString("fn", a.Fn);
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                    Ref(w, g.Ref);
                    break;
                case JoinTransformation j:
                    if (j.On is not null) w.WriteString("on", j.On);
                    if (j.Mode is not null) w.WriteString("mode", j.Mode);
                    break;
                case ReduceTransformation x:
                    Strings(w, "calcs", x.Calcs);
                    break;
                case PivotTransformation p:
                    w.WriteString("row", p.Row);
                    w.WriteString("column", p.Column);
                    w.WriteString("value", p.Value);
                    if (p.Fn is not null) w.WriteString("fn", p.Fn);
                    Ref(w, p.Ref);
                    break;
            }
            Bool(w, "disabled", t.Disabled);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    private static void Ref(Utf8JsonWriter w, string? reference)
    {
        if (reference is not null) w.WriteString("ref", reference);
    }
}
