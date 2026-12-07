using Keel.Criteria;
using Keel.Metadata;
using Keel.Query;
using Keel.Runtime.Query;
using Keel.Runtime.Security;
using Keel.Runtime.Telemetry;

namespace Keel.Runtime.Dashboards;

/// <summary>
/// Model and permission checks of a <see cref="DashboardDocument"/> with ONE caller's permissions (the same field / criteria resolution as
/// code dashboards, <see cref="Views.DashboardRegistry"/>, and the list API): entities, members, criteria (variable nodes resolved as their
/// field, the operator checked against its type), groupings, aggregates, sorts, series and variable entities.
/// <list type="bullet">
/// <item><see cref="Validate"/>: at save, with the AUTHOR's permissions; every problem is a validation error by path (the author's own input).
/// Unknown widget types are custom widgets and allowed, but their queries are validated like any other.</item>
/// <item><see cref="Hidden"/>: at read, with the VIEWER's permissions: the widgets whose queries reference anything the viewer cannot read
/// (also through an object variable over an unreadable entity, or the context object). The viewer still gets the layout.</item>
/// </list>
/// </summary>
public sealed class DashboardValidator
{
    private readonly ModelRegistry _registry;
    private readonly FieldResolver _resolver;
    private readonly EffectivePermissions _permissions;
    private readonly CriteriaContext _context;

    public DashboardValidator(ModelRegistry registry, EffectivePermissions permissions, CriteriaContext context)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _resolver = new FieldResolver(registry);
    }

    /// <summary>Throws one validation error listing every problem; elements in <paramref name="skip"/> (kept from the stored version) are not checked.</summary>
    public void Validate(DashboardDocument doc, IReadOnlySet<string>? skip = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var errors = new DashboardErrors();
        Walk(doc, skip, (path, _, message) => errors.Add(path, message));
        errors.ThrowIfAny();
    }

    /// <summary>The element ids the caller may not see (their queries or variables reference something the caller cannot read).</summary>
    public HashSet<string> Hidden(DashboardDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var hidden = new HashSet<string>(StringComparer.Ordinal);
        Walk(doc, null, (_, element, _) =>
        {
            if (element is not null) hidden.Add(element);
        });
        return hidden;
    }

    /// <summary>Every parsed criteria of the document (variable nodes as null checks), e.g. to load the object sets they name.</summary>
    public static IEnumerable<CriteriaNode> Criteria(DashboardDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        IEnumerable<string?> all = (doc.Variables ?? []).OfType<ObjectVariable>().Select(v => v.Filter)
            .Concat(doc.Elements.SelectMany(e => e.Value.Queries ?? []).Select(q => q switch
            {
                EntityQuery x => x.Filter,
                TelemetryQuery x => x.Filter,
                _ => null,
            }));
        foreach (var json in all)
        {
            if (json is null) continue;
            CriteriaNode? node = null;
            try
            {
                node = DashboardCriteria.ForValidation(json).Criteria;
            }
            catch (KeelQueryException)
            {
                // Reported by the validation itself.
            }
            if (node is not null) yield return node;
        }
    }

    private delegate void Problem(string path, string? element, string message);

    private void Walk(DashboardDocument doc, IReadOnlySet<string>? skip, Problem problem)
    {
        // Variables (and the context object) the caller cannot use: widgets referencing them are hidden.
        var unusable = new HashSet<string>(StringComparer.Ordinal);
        if (doc.ContextEntity is { } contextEntity && ReadableEntity(contextEntity, EntityKind.Entity) is null)
        {
            unusable.Add(DashboardRules.ThisVariable);
            problem("$.context.entity", null, "Unknown or inaccessible entity.");
        }
        var variables = doc.Variables ?? [];
        for (var i = 0; i < variables.Count; i++)
        {
            if (variables[i] is not ObjectVariable v) continue;
            var path = $"$.variables[{i}]";
            if (ReadableEntity(v.Entity, EntityKind.Entity) is not { } entity)
            {
                unusable.Add(v.Name);
                problem(path + ".entity", null, "Unknown or inaccessible entity.");
                continue;
            }
            var ok = Check(path + ".filter", () => Filter(entity, v.Filter), problem, null);
            if (v.ParentMember is { } member)
                ok &= Check(path + ".parentMember", () => _resolver.Resolve(entity, member, _permissions.For(entity), FieldUsage.Filter), problem, null);
            if (!ok) unusable.Add(v.Name);
        }
        foreach (var (id, widget) in doc.Elements)
        {
            if (skip is not null && skip.Contains(id)) continue;
            var queries = widget.Queries ?? [];
            for (var i = 0; i < queries.Count; i++)
            {
                var path = $"$.elements.{id}.queries[{i}]";
                var q = queries[i];
                foreach (var param in Params(q))
                    if (unusable.Contains(param)) problem(path, id, $"Variable '{param}' is not available.");
                CheckQuery(path, id, q, problem);
            }
        }
    }

    private void CheckQuery(string path, string element, WidgetQuery q, Problem problem)
    {
        switch (q)
        {
            case EntityQuery x:
            {
                if (ReadableEntity(x.Entity, null) is not { } entity) { problem(path + ".entity", element, "Unknown or inaccessible entity."); return; }
                var p = _permissions.For(entity);
                Check(path + ".filter", () => Filter(entity, x.Filter), problem, element);
                if (x.TimeField is { } timeField)
                    Check(path + ".timeField", () =>
                    {
                        var f = _resolver.Resolve(entity, timeField, p, FieldUsage.Filter);
                        if (f.DataType is not (DataType.Date or DataType.DateTime)) throw new KeelQueryException($"'{timeField}' is not a date or date-time member.");
                    }, problem, element);
                if (x.GroupBy is { } groupBy) Check(path + ".groupBy", () => _resolver.Resolve(entity, groupBy, p, FieldUsage.Group), problem, element);
                for (var i = 0; i < (x.Aggregates?.Count ?? 0); i++)
                {
                    var a = x.Aggregates![i];
                    if (a.Field is not { } field) continue;
                    Check($"{path}.aggregates[{i}].field", () =>
                        FieldResolver.CheckAggregate(_resolver.Resolve(entity, field, p, FieldUsage.Aggregate), Aggregate(a.Fn)), problem, element);
                }
                for (var i = 0; i < (x.Select?.Count ?? 0); i++)
                {
                    var field = x.Select![i];
                    Check($"{path}.select[{i}]", () => _resolver.Resolve(entity, field, p, FieldUsage.Select), problem, element);
                }
                for (var i = 0; i < (x.Sort?.Count ?? 0); i++)
                {
                    var field = x.Sort![i].Field;
                    Check($"{path}.sort[{i}].field", () => _resolver.Resolve(entity, field, p, FieldUsage.Sort), problem, element);
                }
                break;
            }
            case TelemetryQuery x:
            {
                if (ReadableEntity(x.Entity, EntityKind.Telemetry) is not { } entity) { problem(path + ".entity", element, "Unknown or inaccessible telemetry entity."); return; }
                var p = _permissions.For(entity);
                if (!p.CanReadMember(entity.TimeIndex)) problem(path + ".entity", element, "Unknown or inaccessible telemetry entity.");
                Check(path + ".filter", () => Filter(entity, x.Filter), problem, element);
                for (var i = 0; i < x.Series.Count; i++)
                {
                    var s = x.Series[i];
                    Check($"{path}.series[{i}].field", () =>
                    {
                        var f = _resolver.Resolve(entity, s.Field, p, s.Fn is "count" or "last" ? FieldUsage.Select : FieldUsage.Aggregate);
                        if (s.Fn is not ("count" or "last") && f.DataType is not (DataType.Int32 or DataType.Int64 or DataType.Decimal or DataType.Double))
                            throw new KeelQueryException($"'{s.Field}' is not a numeric member.");
                    }, problem, element);
                }
                if (x.SplitBy is { } splitBy) Check(path + ".splitBy", () => _resolver.Resolve(entity, splitBy, p, FieldUsage.Group), problem, element);
                if (x.Bucket is { } bucket && Telemetry.SeriesBuckets.IsBusiness(bucket) && entity.BusinessZone is null)
                    problem(path + ".bucket", element, $"'{entity.Id}' has no business zone (productionDay / shift buckets).");
                break;
            }
            case LatestQuery x:
                Series(path, element, x.Entity, x.Series ?? [], problem);
                break;
            case ObjectSeriesQuery x:
                Series(path, element, x.Entity, [.. x.Series.Select(s => s.Field)], problem);
                break;
            case AlarmQuery x:
                if (x.Entity is { } alarmEntity && ReadableEntity(alarmEntity, EntityKind.Entity) is null)
                    problem(path + ".entity", element, "Unknown or inaccessible entity.");
                break;
        }
    }

    private void Series(string path, string element, string entityId, IReadOnlyList<string> names, Problem problem)
    {
        if (ReadableEntity(entityId, EntityKind.Entity) is not { } entity || entity.Series.Count == 0)
        {
            problem(path + ".entity", element, "Unknown or inaccessible entity with time series.");
            return;
        }
        for (var i = 0; i < names.Count; i++)
        {
            var name = names[i];
            Check($"{path}.series[{i}]", () => SeriesAccess.Require(_registry, _permissions, entity, name), problem, element);
        }
    }

    /// <summary>The entity <paramref name="id"/> when it exists (of <paramref name="kind"/>, or Entity / Telemetry) and the caller may read it.</summary>
    private EntityDescriptor? ReadableEntity(string id, EntityKind? kind) =>
        _registry.Find(id) is { } e && (kind is null ? e.Kind is EntityKind.Entity or EntityKind.Telemetry : e.Kind == kind) && _permissions.For(e).CanRead ? e : null;

    private void Filter(EntityDescriptor entity, string? json)
    {
        if (json is null) return;
        var (criteria, nodes) = DashboardCriteria.ForValidation(json);
        var p = _permissions.For(entity);
        CriteriaWalker.Validate(_resolver, entity, criteria, p, _context);
        foreach (var n in nodes)
        {
            var f = _resolver.Resolve(entity, n.Field, p, FieldUsage.Filter);
            if (n.Operator is { } op) FieldResolver.CheckOperator(f, op);
            else FieldResolver.CheckSetOperator(f, between: false);
        }
    }

    private static AggregateFunction Aggregate(string fn) => fn switch
    {
        "sum" => AggregateFunction.Sum,
        "avg" => AggregateFunction.Avg,
        "min" => AggregateFunction.Min,
        "max" => AggregateFunction.Max,
        _ => AggregateFunction.Count,
    };

    /// <summary>The variables a query references (criteria variable nodes, <c>ids</c> / <c>id</c> parameters).</summary>
    public static IEnumerable<string> Params(WidgetQuery q)
    {
        ArgumentNullException.ThrowIfNull(q);
        var filter = q switch { EntityQuery x => x.Filter, TelemetryQuery x => x.Filter, _ => null };
        var ids = q switch { LatestQuery x => x.Ids, ObjectSeriesQuery x => x.Id, AlarmQuery x => x.Ids, _ => null };
        var result = new List<string>();
        if (ids?.Param is { } param) result.Add(param);
        if (filter is not null)
        {
            try
            {
                result.AddRange(DashboardCriteria.Params(filter));
            }
            catch (KeelQueryException)
            {
                // Malformed: reported by the filter check.
            }
        }
        return result;
    }

    private static bool Check(string path, Action check, Problem problem, string? element)
    {
        try
        {
            check();
            return true;
        }
        catch (KeelQueryException ex)
        {
            problem(path, element, ex.Message);
            return false;
        }
    }
}
