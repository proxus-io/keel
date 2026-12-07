using Keel.Criteria;
using Keel.Metadata;
using Keel.Runtime.Query;
using Keel.Runtime.Security;
using Keel.Security;
using Keel.Views;

namespace Keel.Runtime.Views;

/// <summary>A validated dashboard (<see cref="Dashboard"/>): id <c>{Module}.{Name}</c>, untrimmed widgets in declaration order.</summary>
public sealed record DashboardDefinition(string Id, string Module, string Name, string Caption, string? NavigationGroup, int Order,
    int RefreshSeconds, IReadOnlyList<DashboardWidgetSpec> Widgets);

/// <summary>
/// Builds and validates the dashboards of every module at startup (system mode: existence, types, groupable / sortable members, list
/// views, trend charts). Problems are developer errors: one <see cref="InvalidOperationException"/> lists all of them.
/// <see cref="Visible"/> is the per-caller trim: a widget over an entity, member or criteria the caller cannot read is dropped.
/// </summary>
public static class DashboardRegistry
{
    public const int MaxTake = 50;
    public const int MaxMarkdown = 4000;

    public static IReadOnlyList<DashboardDefinition> Build(ModelRegistry registry, IReadOnlyDictionary<string, ViewDefinition> views)
    {
        var errors = new List<string>();
        var result = new List<DashboardDefinition>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var resolver = new FieldResolver(registry);
        var context = CriteriaContext.For(new CurrentUser(Guid.Empty, Guid.Empty, "system", []), DateTimeOffset.UnixEpoch);
        foreach (var module in registry.Modules)
        {
            foreach (var dashboard in module.Dashboards)
            {
                var builder = new DashboardBuilder();
                dashboard.Configure(builder);
                var id = module.Name + "." + dashboard.Name;
                void Error(string message) => errors.Add($"Dashboard '{id}': {message}");
                if (!IsIdentifier(dashboard.Name)) Error("the name must be a C# identifier.");
                if (!ids.Add(id)) Error("declared twice.");
                if (builder.Refresh != 0 && builder.Refresh is < 10 or > 86_400) Error("RefreshSeconds must be 0 or between 10 and 86400.");
                if (builder.Widgets.Count == 0) Error("it has no widgets.");
                foreach (var w in builder.Widgets) Validate(registry, views, resolver, context, w, m => Error($"widget '{w.Id}': {m}"));
                result.Add(new DashboardDefinition(id, module.Name, dashboard.Name, builder.CaptionText ?? ViewIds.Words(dashboard.Name),
                    builder.Group, builder.OrderValue, builder.Refresh, [.. builder.Widgets]));
            }
        }
        if (errors.Count > 0)
            throw new InvalidOperationException("Keel: invalid dashboards:" + Environment.NewLine + string.Join(Environment.NewLine, errors));
        return [.. result.OrderBy(d => d.Order).ThenBy(d => d.Id, StringComparer.Ordinal)];
    }

    private static void Validate(ModelRegistry registry, IReadOnlyDictionary<string, ViewDefinition> views, FieldResolver resolver,
        CriteriaContext context, DashboardWidgetSpec w, Action<string> error)
    {
        if (!IsIdentifier(w.Id)) error("the id must be a C# identifier.");
        if (w.Span is < 1 or > 12) error("Span must be between 1 and 12.");
        if (w.Kind == DashboardWidgetKind.Text)
        {
            if (string.IsNullOrWhiteSpace(w.Markdown) || w.Markdown.Length > MaxMarkdown) error($"the text must have 1 to {MaxMarkdown} characters.");
            return;
        }
        var entity = w.EntityId is null ? null : registry.Find(w.EntityId);
        if (w.Kind == DashboardWidgetKind.Trend)
        {
            if (entity is not { Kind: EntityKind.Telemetry }) { error($"'{w.EntityId}' is not a telemetry entity."); return; }
            if (!entity.TrendCharts.Any(c => c.Name == w.TrendChart)) error($"'{w.EntityId}' has no trend chart '{w.TrendChart}'.");
            if (!TrendChartDescriptor.RangePresets.Contains(w.Range ?? "")) error($"range '{w.Range}' is not one of {string.Join(", ", TrendChartDescriptor.RangePresets)}.");
            if (w.Bucket is { } bucket && (Telemetry.SeriesBuckets.IsBusiness(bucket) ? entity.BusinessZone is null : Telemetry.SeriesBuckets.Seconds(bucket) is null && bucket != "auto"))
                error($"bucket '{bucket}' is not valid for '{w.EntityId}'.");
            return;
        }
        if (entity is not { Kind: EntityKind.Entity }) { error($"'{w.EntityId}' is not an [Entity] of the model."); return; }
        Check(error, () =>
        {
            if (w.Criteria is { } criteria) CriteriaWalker.Validate(resolver, entity, criteria, null, context);
        });
        switch (w.Kind)
        {
            case DashboardWidgetKind.Kpi:
                CheckAggregate(resolver, entity, w, error);
                if (w.CompareMember is not null || w.CompareDays != 0 || w.ComparePeriod != ComparePeriod.None)
                {
                    if (w.ComparePeriod != ComparePeriod.None)
                    {
                        if (w.CompareDays != 0) error("CompareTo takes either days or a calendar period, not both.");
                        if (!Enum.IsDefined(w.ComparePeriod)) error("Unknown CompareTo period.");
                    }
                    if (w.CompareTimeZone is { } zone && (w.ComparePeriod == ComparePeriod.None || Keel.Runtime.Time.KeelTimeZones.Normalize(zone) != zone))
                        error($"CompareTo time zone '{zone}' must be a known IANA zone id of a calendar comparison.");
                    else if (w.ComparePeriod == ComparePeriod.None && w.CompareDays is < 1 or > 3650)
                        error("CompareTo days must be between 1 and 3650.");
                    Check(error, () =>
                    {
                        var f = resolver.Resolve(entity, w.CompareMember ?? "", null, FieldUsage.Filter);
                        if (f.DataType is not (DataType.Date or DataType.DateTime)) error($"'{w.CompareMember}' is not a date or date-time member.");
                    });
                }
                break;
            case DashboardWidgetKind.Chart:
                CheckAggregate(resolver, entity, w, error);
                if (w.Take is < 1 or > MaxTake) error($"Top must be between 1 and {MaxTake}.");
                Check(error, () => resolver.Resolve(entity, w.GroupBy ?? "", null, FieldUsage.Group));
                break;
            case DashboardWidgetKind.List:
                if (w.Take is < 1 or > MaxTake) error($"Take must be between 1 and {MaxTake}.");
                if (!views.ContainsKey(ViewIds.For(entity.Id, ViewKind.List, w.View))) error($"'{entity.Id}' has no list view '{w.View}'.");
                if (w.SortMember is not null) Check(error, () => resolver.Resolve(entity, w.SortMember, null, FieldUsage.Sort));
                break;
        }
    }

    private static void CheckAggregate(FieldResolver resolver, EntityDescriptor entity, DashboardWidgetSpec w, Action<string> error)
    {
        if (w.Aggregate == DashboardAggregate.Count) return;
        Check(error, () =>
        {
            var f = resolver.Resolve(entity, w.Member ?? "", null, FieldUsage.Aggregate);
            if (f.DataType is not (DataType.Int32 or DataType.Int64 or DataType.Decimal or DataType.Double))
                error($"'{w.Member}' is not a numeric member.");
        });
    }

    private static void Check(Action<string> error, Action check)
    {
        try
        {
            check();
        }
        catch (KeelQueryException ex)
        {
            error(ex.Message);
        }
    }

    /// <summary>
    /// The widgets the caller may see: Text always; entity widgets when the entity is readable and every field they use (criteria,
    /// aggregate, comparison, grouping, sorting) resolves with the caller's permissions; trends when the telemetry entity and the chart's
    /// members are readable. Unreadable widgets are dropped entirely (no placeholder, no caption).
    /// </summary>
    public static List<DashboardWidgetSpec> Visible(ModelRegistry registry, DashboardDefinition dashboard, EffectivePermissions permissions,
        CriteriaContext context)
    {
        var resolver = new FieldResolver(registry);
        var visible = new List<DashboardWidgetSpec>();
        foreach (var w in dashboard.Widgets)
            if (IsVisible(registry, resolver, w, permissions, context)) visible.Add(w);
        return visible;
    }

    private static bool IsVisible(ModelRegistry registry, FieldResolver resolver, DashboardWidgetSpec w, EffectivePermissions permissions,
        CriteriaContext context)
    {
        if (w.Kind == DashboardWidgetKind.Text) return true;
        if (w.EntityId is null || registry.Find(w.EntityId) is not { } entity) return false;
        var p = permissions.For(entity);
        if (!p.CanRead) return false;
        if (w.Kind == DashboardWidgetKind.Trend)
        {
            var chart = entity.TrendCharts.FirstOrDefault(c => c.Name == w.TrendChart);
            return chart is not null && chart.Members.All(p.CanReadMember) && (chart.SplitBy < 0 || p.CanReadMember(chart.SplitBy))
                && p.CanReadMember(entity.TimeIndex);
        }
        try
        {
            if (w.Criteria is { } criteria) CriteriaWalker.Validate(resolver, entity, criteria, p, context);
            if (w.Kind is DashboardWidgetKind.Kpi or DashboardWidgetKind.Chart && w.Aggregate != DashboardAggregate.Count)
                resolver.Resolve(entity, w.Member!, p, FieldUsage.Aggregate);
            if (w.CompareMember is not null) resolver.Resolve(entity, w.CompareMember, p, FieldUsage.Filter);
            if (w.Kind == DashboardWidgetKind.Chart) resolver.Resolve(entity, w.GroupBy!, p, FieldUsage.Group);
            if (w.SortMember is not null) resolver.Resolve(entity, w.SortMember, p, FieldUsage.Sort);
            return true;
        }
        catch (KeelQueryException)
        {
            return false;
        }
    }

    private static bool IsIdentifier(string? s) =>
        !string.IsNullOrEmpty(s) && (char.IsLetter(s[0]) || s[0] == '_') && s.All(c => char.IsLetterOrDigit(c) || c == '_') && s.Length <= 64;
}
