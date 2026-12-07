using Keel.Metadata;
using Keel.Runtime.Query;
using Keel.Runtime.Security;
using Keel.Views;

namespace Keel.Runtime.Views;

/// <summary>
/// Trims a merged view for one role set. Runs AFTER every merge and only removes, so no layer can widen what reaches the client:
/// <list type="bullet">
/// <item>member items stay when the member is in the caller's meta (readable, writable or creatable); calculated items when
/// <see cref="EntityPermissions.CanReadCalculated"/>; collections when owner and element are readable;</item>
/// <item>columns stay when the member is readable (series columns of list views: when the series is readable,
/// <see cref="Telemetry.SeriesAccess"/>); <c>panel:history</c> when <see cref="EffectivePermissions.CanReadHistory"/>;
/// <c>panel:attachments</c> when <see cref="EffectivePermissions.CanReadAttachments"/>;</item>
/// <item>groups, tabs and tabs containers left without content (spaces do not count) are pruned recursively;</item>
/// <item>sort and groupBy on unreadable members are dropped.</item>
/// </list>
/// </summary>
public static class ViewTrimmer
{
    public static ViewDefinition Trim(ModelRegistry registry, EntityDescriptor entity, ViewDefinition view, EffectivePermissions permissions)
    {
        var p = permissions.For(entity);
        var root = TrimNode(view.Root, n => Keeps(registry, entity, n, p, permissions, view.Kind)) ?? view.Root with { Children = [] };
        return view with
        {
            Root = root,
            Sort = [.. view.Sort.Where(s => p.CanRead && p.CanReadMember(s.Member))],
            GroupBy = view.GroupBy is { } g && p.CanRead && p.CanReadMember(g) ? g : null,
        };
    }

    private static bool Keeps(ModelRegistry registry, EntityDescriptor e, LayoutNode n, EntityPermissions p, EffectivePermissions permissions, ViewKind kind)
    {
        switch (n.Type)
        {
            case LayoutNodeType.Column:
                if (e.FindMember(n.Id) is { } column) return p.CanRead && p.CanReadMember(column.Index);
                return kind == ViewKind.List && ViewRules.IsSeriesColumn(e, n.Id)
                    && Telemetry.SeriesAccess.CanRead(registry, permissions, e, e.FindSeries(n.Id)!);
            case LayoutNodeType.Item:
                if (e.FindMember(n.Id) is { } m)
                    return kind == ViewKind.Detail && (p.CanReadMember(m.Index) || p.CanWriteMember(m.Index) || p.CanCreateMember(m.Index));
                return e.FindCalculated(n.Id) is { } c && p.CanReadCalculated(c);
            case LayoutNodeType.Collection:
                return p.CanRead && e.FindCollection(n.Id) is { } coll && permissions.CanReadCollection(coll);
            case LayoutNodeType.Panel:
                return kind == ViewKind.Detail && (n.Id == ViewIds.HistoryPanel ? permissions.CanReadHistory(e)
                    : n.Id == ViewIds.AttachmentsPanel ? permissions.CanReadAttachments(e)
                    : n.Id == ViewIds.TrendsPanel ? ScopedTrends(registry, e, permissions).Any()
                    : n.Id == ViewIds.RelationsPanel ? Graph.GraphRules.Traversable(registry, permissions, e.Id).Any()
                    : n.Id == ViewIds.SeriesPanel ? Telemetry.SeriesAccess.Readable(registry, permissions, e).Any()
                    : n.Id == ViewIds.AlarmsPanel && registry.Entities.SelectMany(x => x.Alarms).Any(a => a.ScopeEntityId == e.Id
                        && Alarms.AlarmSecurity.Access(permissions, registry, a) != Alarms.AlarmAccess.None));
            default:
                return true;
        }
    }

    /// <summary>
    /// The trend charts scoped to <paramref name="scope"/> that the caller can use: the telemetry entity is readable, the scope member is
    /// readable, and at least one plotted member is readable (the chart's own trimming happens in the meta of the telemetry entity).
    /// </summary>
    public static IEnumerable<(EntityDescriptor Telemetry, TrendChartDescriptor Chart)> ScopedTrends(ModelRegistry registry, EntityDescriptor scope,
        EffectivePermissions permissions)
    {
        foreach (var t in registry.Entities)
        {
            if (t.Kind != EntityKind.Telemetry || t.TrendCharts.Count == 0) continue;
            var tp = permissions.For(t);
            if (!tp.CanRead || !tp.CanReadMember(t.TimeIndex)) continue;
            foreach (var c in t.TrendCharts)
                if (c.ScopeEntityId == scope.Id && tp.CanReadMember(c.Scope) && c.Members.Any(tp.CanReadMember)) yield return (t, c);
        }
    }

    /// <summary>Null when the node is removed (a leaf the caller may not see, or a container left empty).</summary>
    private static LayoutNode? TrimNode(LayoutNode node, Func<LayoutNode, bool> keeps)
    {
        if (!node.IsContainer) return keeps(node) ? node : null;
        var children = new List<LayoutNode>(node.Children.Count);
        foreach (var c in node.Children)
            if (TrimNode(c, keeps) is { } kept) children.Add(kept);
        if (node.Type != LayoutNodeType.Root && children.All(c => c.Type == LayoutNodeType.Space)) return null;
        return node with { Children = children };
    }

    /// <summary>Wire field of a list column: the reference's lookup path when its target and display member are readable, else the member name.</summary>
    public static string ColumnField(ModelRegistry registry, MemberDescriptor m, EffectivePermissions permissions) =>
        LookupPath(registry, m, permissions) ?? m.Name;

    /// <summary>"Category.Name" for a reference whose target and target display member are readable.</summary>
    public static string? LookupPath(ModelRegistry registry, MemberDescriptor m, EffectivePermissions permissions)
    {
        if (m.ReferenceEntityId is not { } targetId) return null;
        var target = registry.Get(targetId);
        var tp = permissions.For(target);
        return tp.CanRead && tp.CanReadMember(target.DisplayIndex) ? FieldResolver.ReferenceName(m) + "." + target.Display.Name : null;
    }

    /// <summary>Member and calculated ids of a detail layout in depth-first order (the meta's flattened <c>items</c>).</summary>
    public static IEnumerable<string> ItemIds(EntityDescriptor e, LayoutNode root) =>
        root.Descendants().Where(n => n.Type == LayoutNodeType.Item)
            .Select(n => e.FindMember(n.Id)?.Id ?? e.FindCalculated(n.Id)?.Id).OfType<string>();
}
