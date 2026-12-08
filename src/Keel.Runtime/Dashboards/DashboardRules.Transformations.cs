using Keel.Runtime.Dashboards.Expressions;

namespace Keel.Runtime.Dashboards;

/// <summary>Rules of expression queries and widget transformations (client-side data shaping, checked at save).</summary>
public static partial class DashboardRules
{
    /// <summary>
    /// Expression queries: the expression parses and checks in query context (refs of the same widget; no reference to itself, also not
    /// through other expression queries), errors reported as <c>message (code at offset).</c>; name and unit within limits.
    /// </summary>
    private static void CheckExpressions(DashboardErrors e, string path, IReadOnlyList<WidgetQuery> queries)
    {
        if (!queries.Any(q => q is ExpressionQuery)) return;
        var refs = queries.Select(q => q.Ref).ToArray();
        var dependencies = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var q in queries)
            if (q is ExpressionQuery x && DashboardExpression.Parse(x.Expression).Info is { } info) dependencies.TryAdd(x.Ref, info.Refs);
        for (var i = 0; i < queries.Count; i++)
        {
            if (queries[i] is not ExpressionQuery x) continue;
            var p = $"{path}.queries[{i}]";
            if (DashboardExpression.Check(x.Expression, new QueryExprContext(refs, x.Ref, dependencies)) is { } error) e.Add(p + ".expression", error.ToString());
            Text(e, p + ".name", x.Name, MaxTitle);
            if (x.Unit is { Length: > MaxUnit }) e.Add(p + ".unit", $"At most {MaxUnit} characters.");
        }
    }

    private static void CheckTransformations(DashboardErrors e, string path, DashboardWidget w)
    {
        if (w.Transformations is not { } list) return;
        var tp = path + ".transformations";
        var refs = (w.Queries ?? []).Select(q => q.Ref).ToHashSet(StringComparer.Ordinal);
        if (list.Count > 0 && refs.Count == 0) e.Add(tp, "Transformations need a widget with queries.");
        if (list.Count > MaxTransformations) e.Add(tp, $"At most {MaxTransformations} transformations.");
        for (var i = 0; i < Math.Min(list.Count, MaxTransformations); i++)
        {
            var t = list[i];
            var p = $"{tp}[{i}]";
            if (t.Ref is { } reference && !refs.Contains(reference)) e.Add(p + ".ref", $"Unknown query '{Clip(reference)}'.");
            switch (t)
            {
                case CalculateFieldTransformation c:
                    RowExpression(e, p + ".expression", c.Expression);
                    if (c.Alias.Trim().Length is 0 || c.Alias.Length > MaxAlias) e.Add(p + ".alias", $"The alias has 1 to {MaxAlias} characters.");
                    if (c.Unit is { Length: > MaxUnit }) e.Add(p + ".unit", $"At most {MaxUnit} characters.");
                    break;
                case FilterRowsTransformation f:
                    RowExpression(e, p + ".expression", f.Expression);
                    break;
                case OrganizeTransformation o:
                    Fields(e, p + ".exclude", o.Exclude, 0, MaxOrganizeFields);
                    Fields(e, p + ".order", o.Order, 0, MaxOrganizeFields);
                    if (o.Rename is { } rename)
                    {
                        if (rename.Count > MaxOrganizeFields) e.Add(p + ".rename", $"At most {MaxOrganizeFields} entries.");
                        foreach (var (field, text) in rename)
                        {
                            Field(e, $"{p}.rename", field);
                            Text(e, $"{p}.rename.{Clip(field)}", text, MaxTitle);
                        }
                    }
                    break;
                case SortByTransformation s:
                    Field(e, p + ".field", s.Field);
                    break;
                case LimitTransformation l:
                    if (l.Count is < 1 or > MaxLimit) e.Add(p + ".count", $"count is 1 to {MaxLimit}.");
                    break;
                case GroupByTransformation g:
                    Fields(e, p + ".by", g.By, 1, MaxGroupBy);
                    if (g.Aggregates.Count > MaxTransformAggregates) e.Add(p + ".aggregates", $"At most {MaxTransformAggregates} aggregates.");
                    for (var j = 0; j < g.Aggregates.Count; j++)
                    {
                        Field(e, $"{p}.aggregates[{j}].field", g.Aggregates[j].Field);
                        Function(e, $"{p}.aggregates[{j}].fn", g.Aggregates[j].Fn);
                    }
                    break;
                case JoinTransformation j:
                    if (j.On is { } on) Field(e, p + ".on", on);
                    if (j.Mode is { } mode && mode is not ("inner" or "outer")) e.Add(p + ".mode", "Expected inner or outer.");
                    break;
                case ReduceTransformation r:
                    if (r.Calcs.Count is 0 || r.Calcs.Count > MaxReduceCalcs) e.Add(p + ".calcs", $"1 to {MaxReduceCalcs} calcs.");
                    for (var j = 0; j < r.Calcs.Count; j++)
                        if (Array.IndexOf(DashboardJson.ReduceCalcs, r.Calcs[j]) < 0)
                            e.Add($"{p}.calcs[{j}]", $"Expected one of {string.Join(", ", DashboardJson.ReduceCalcs)}.");
                    break;
                case PivotTransformation v:
                    Field(e, p + ".row", v.Row);
                    Field(e, p + ".column", v.Column);
                    Field(e, p + ".value", v.Value);
                    if (v.Fn is { } fn) Function(e, p + ".fn", fn);
                    break;
            }
        }
    }

    /// <summary>A row expression (calculateField / filterRows): no $refs; fields are unknown to the server, so they are not checked.</summary>
    private static void RowExpression(DashboardErrors e, string p, string expression)
    {
        if (DashboardExpression.Check(expression, new RowExprContext()) is { } error) e.Add(p, error.ToString());
    }

    private static void Fields(DashboardErrors e, string p, IReadOnlyList<string>? fields, int min, int max)
    {
        if (fields is null) return;
        if (fields.Count < min || fields.Count > max) e.Add(p, min > 0 ? $"{min} to {max} fields." : $"At most {max} fields.");
        for (var i = 0; i < Math.Min(fields.Count, max); i++) Field(e, $"{p}[{i}]", fields[i]);
    }

    private static void Field(DashboardErrors e, string p, string field)
    {
        if (field.Trim().Length is 0 || field.Length > MaxFieldName) e.Add(p, $"A field name has 1 to {MaxFieldName} characters.");
    }

    private static void Function(DashboardErrors e, string p, string fn)
    {
        if (Array.IndexOf(DashboardJson.TransformFunctions, fn) < 0) e.Add(p, $"Expected one of {string.Join(", ", DashboardJson.TransformFunctions)}.");
    }
}
