using System.Collections.Frozen;
using Keel.Metadata;
using Keel.Views;

namespace Keel.Runtime.Views;

/// <summary>
/// The code-layer views of the model, built once at startup: defaults (<see cref="DefaultViewBuilder"/>) → fluent
/// <see cref="EntityViews{T}"/> classes in module order (a later definition of the same view replaces the earlier one) → app JSON
/// layers (<see cref="ViewMerger"/>; orphaned ops are skipped and kept in <see cref="CodeIssues"/>). Views here are untrimmed: the
/// per-caller <see cref="ViewTrimmer"/> runs after every merge. Errors of fluent views are developer errors and fail fast (one
/// exception listing all of them).
/// </summary>
/// <remarks>Appearance rules are parsed here too (<see cref="AppearanceRules"/>).</remarks>
public sealed class ViewRegistry : IViewSource
{
    private readonly FrozenDictionary<string, ViewDefinition[]> _byEntity;
    private readonly FrozenDictionary<string, AppearanceRule[]> _appearance;

    private ViewRegistry(FrozenDictionary<string, ViewDefinition> views, IReadOnlyList<ViewMergeIssue> issues,
        FrozenDictionary<string, AppearanceRule[]> appearance)
    {
        Views = views;
        CodeIssues = issues;
        _appearance = appearance;
        _byEntity = views.Values.GroupBy(v => v.EntityId, StringComparer.Ordinal)
            .ToFrozenDictionary(g => g.Key, g => g.OrderBy(Rank).ThenBy(v => v.Id, StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);
    }

    public FrozenDictionary<string, ViewDefinition> Views { get; }

    /// <summary>Validated dashboards of every module (<see cref="DashboardRegistry"/>), by order then id.</summary>
    public IReadOnlyList<DashboardDefinition> Dashboards { get; private init; } = [];

    public DashboardDefinition? FindDashboard(string id)
    {
        foreach (var d in Dashboards)
            if (d.Id == id) return d;
        return null;
    }

    /// <summary>Ops of code layers (app JSON) that could not be applied (logged once at startup).</summary>
    public IReadOnlyList<ViewMergeIssue> CodeIssues { get; }

    /// <summary>Views of an entity: default detail, list and lookup first, then named views by id.</summary>
    public IReadOnlyList<ViewDefinition> ViewsOf(string entityId) => _byEntity.TryGetValue(entityId, out var v) ? v : [];

    /// <summary>Parsed appearance rules of an entity (declaration order).</summary>
    public IReadOnlyList<AppearanceRule> AppearanceOf(string entityId) => _appearance.TryGetValue(entityId, out var a) ? a : [];

    public ViewDefinition? Find(string viewId) => Views.TryGetValue(viewId, out var v) ? v : null;

    public ViewDefinition Default(string entityId, ViewKind kind) =>
        Find(ViewIds.For(entityId, kind)) ?? throw new KeyNotFoundException($"No {ViewIds.KindSuffix(kind)} for '{entityId}'.");

    private static int Rank(ViewDefinition v) => v.Name is not null ? 3 : v.Kind switch { ViewKind.Detail => 0, ViewKind.List => 1, _ => 2 };

    /// <summary>Builds the code-layer views; throws <see cref="InvalidOperationException"/> listing every fluent-view error.</summary>
    public static ViewRegistry Build(ModelRegistry registry, IReadOnlyList<ViewLayer>? codeLayers = null, Audit.AuditPolicy? audit = null)
    {
        audit ??= Audit.AuditPolicy.Default;
        var views = new Dictionary<string, ViewDefinition>(StringComparer.Ordinal);
        foreach (var e in registry.Entities)
            foreach (var v in DefaultViewBuilder.Build(e)) views[v.Id] = v;

        var errors = new List<string>();
        foreach (var module in registry.Modules)
        {
            foreach (var fluent in module.Views)
            {
                if (registry.Find(fluent.EntityId) is not { Kind: EntityKind.Entity } entity)
                {
                    errors.Add($"Views of '{fluent.EntityId}' ({module.Name}): not an [Entity] of the model.");
                    continue;
                }
                var builder = new ViewsBuilder();
                fluent.Configure(builder);
                foreach (var spec in builder.Specs)
                    if (FluentViews.Resolve(entity, spec, errors) is { } view) views[view.Id] = view;
            }
        }
        // Entities that trend charts are scoped to get the Trends tab (before History, which stays last).
        foreach (var scoped in registry.Entities.SelectMany(t => t.TrendCharts).Select(c => c.ScopeEntityId).OfType<string>().Distinct(StringComparer.Ordinal))
            if (views.TryGetValue(ViewIds.For(scoped, ViewKind.Detail), out var scopedDetail)) views[scopedDetail.Id] = DefaultViewBuilder.WithTrends(scopedDetail);
        // Entities with [Attachments] get the Attachments tab (before History).
        foreach (var e in registry.Entities.Where(e => e.Attachments is not null))
            if (views.TryGetValue(ViewIds.For(e.Id, ViewKind.Detail), out var withFiles)) views[withFiles.Id] = DefaultViewBuilder.WithAttachments(withFiles);
        // Entities that alarm rules are about get the Alarms tab (after Trends, before History).
        foreach (var scoped in registry.Entities.SelectMany(t => t.Alarms).Select(a => a.ScopeEntityId).Distinct(StringComparer.Ordinal))
            if (views.TryGetValue(ViewIds.For(scoped, ViewKind.Detail), out var alarmDetail)) views[alarmDetail.Id] = DefaultViewBuilder.WithAlarms(alarmDetail);
        // Entities with time-series properties get the Series tab (after Alarms, before Relations and History).
        foreach (var e in registry.Entities.Where(e => e.Series.Count > 0))
            if (views.TryGetValue(ViewIds.For(e.Id, ViewKind.Detail), out var seriesDetail)) views[seriesDetail.Id] = DefaultViewBuilder.WithSeries(seriesDetail);
        // Entities taking part in a declared (non-default) relation get the Relations tab (after Alarms, before History).
        foreach (var related in registry.Relations.Where(r => !r.IsDefault).SelectMany(r => new[] { r.SourceEntityId, r.TargetEntityId })
                     .Distinct(StringComparer.Ordinal))
            if (views.TryGetValue(ViewIds.For(related, ViewKind.Detail), out var relatedDetail))
                views[relatedDetail.Id] = DefaultViewBuilder.WithRelations(relatedDetail);
        // Audited entities get the History tab in their default detail view (after fluent views, before code layers).
        foreach (var e in registry.Entities.Where(audit.IsAudited))
            if (views.TryGetValue(ViewIds.For(e.Id, ViewKind.Detail), out var detail)) views[detail.Id] = DefaultViewBuilder.WithHistory(detail);
        if (errors.Count > 0)
            throw new InvalidOperationException("Keel: invalid entity views:" + Environment.NewLine + string.Join(Environment.NewLine, errors));

        IReadOnlyList<ViewMergeIssue> issues = [];
        if (codeLayers is { Count: > 0 })
        {
            var merged = ViewMerger.Merge(registry, views, codeLayers);
            issues = merged.Issues;
            foreach (var (id, view) in merged.Views) views[id] = view;
        }
        return new ViewRegistry(views.ToFrozenDictionary(StringComparer.Ordinal), issues, AppearanceRules.Build(registry))
        {
            Dashboards = DashboardRegistry.Build(registry, views),
        };
    }
}

/// <summary>Merged (untrimmed) views and appearance rules per entity: the code layers, or the code layers plus database layers.</summary>
public interface IViewSource
{
    IReadOnlyList<ViewDefinition> ViewsOf(string entityId);
    IReadOnlyList<AppearanceRule> AppearanceOf(string entityId);
}
