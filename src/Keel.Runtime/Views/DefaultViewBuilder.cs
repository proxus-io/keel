using Keel.Metadata;
using Keel.Views;

namespace Keel.Runtime.Views;

/// <summary>
/// Default views of an entity, a pure function of its compiled descriptor (no reflection, deterministic):
/// <list type="bullet">
/// <item>Detail: a 2-column root with the visible non-key members (Order, then declaration), wide ones (json, long strings) spanning
/// the row; then calculated members; then aggregated collections inline; then <c>tabs:Collections</c> with one tab per other
/// collection.</item>
/// <item>List: one column per visible non-key member; telemetry sorts by its time member, newest first.</item>
/// <item>Lookup: the display member.</item>
/// </list>
/// Also places the members a fluent view's <c>Rest()</c> leaves unplaced.
/// </summary>
public static class DefaultViewBuilder
{
    public const int DetailColumns = 2;
    public const string CollectionTabsId = "tabs:Collections";

    public static IReadOnlyList<ViewDefinition> Build(EntityDescriptor entity) => [Detail(entity), List(entity), Lookup(entity)];

    /// <summary>The same rule as the web client's former <c>isWide</c>: json, or a string longer than 250 (or unbounded).</summary>
    public static bool IsWide(MemberDescriptor m) =>
        m.DataType == DataType.Json || (m.DataType == DataType.String && (m.MaxLength is null || m.MaxLength > 250));

    /// <summary>Visible non-key members in default order.</summary>
    public static IEnumerable<MemberDescriptor> DefaultMembers(EntityDescriptor e) =>
        e.Members.Where(m => !m.Hidden && !m.IsKey).OrderBy(m => m.Order).ThenBy(m => m.Index);

    public static ViewDefinition Detail(EntityDescriptor e) => new()
    {
        Id = ViewIds.For(e.Id, ViewKind.Detail),
        EntityId = e.Id,
        Kind = ViewKind.Detail,
        Root = new LayoutNode
        {
            Id = ViewIds.Root, Type = LayoutNodeType.Root, Columns = DetailColumns,
            Children = DetailItems(e, DetailColumns, new HashSet<string>(StringComparer.Ordinal)),
        },
    };

    /// <summary>Detail nodes for every default member, calculated member and collection whose name is not in <paramref name="skip"/>.</summary>
    public static List<LayoutNode> DetailItems(EntityDescriptor e, int columns, IReadOnlySet<string> skip)
    {
        var nodes = new List<LayoutNode>();
        foreach (var m in DefaultMembers(e).Where(m => !skip.Contains(m.Name)))
            nodes.Add(new LayoutNode { Id = m.Name, Type = LayoutNodeType.Item, Span = IsWide(m) ? columns : 1 });
        foreach (var c in e.Calculated.Where(c => !skip.Contains(c.Name)).OrderBy(c => c.Order))
            nodes.Add(new LayoutNode { Id = c.Name, Type = LayoutNodeType.Item });
        var collections = e.Collections.Where(c => !skip.Contains(c.Name)).OrderBy(c => c.Order).ToList();
        foreach (var c in collections.Where(c => c.IsAggregated))
            nodes.Add(new LayoutNode { Id = c.Name, Type = LayoutNodeType.Collection, Display = ViewRules.InlineDisplay, Span = columns });
        var tabbed = collections.Where(c => !c.IsAggregated).ToList();
        if (tabbed.Count == 0) return nodes;
        var tabIdsFree = !skip.Contains(CollectionTabsId) && tabbed.All(c => !skip.Contains(ViewIds.Tab(c.Name)));
        if (!tabIdsFree)
        {
            foreach (var c in tabbed) nodes.Add(ListCollection(c, columns));
            return nodes;
        }
        nodes.Add(new LayoutNode
        {
            Id = CollectionTabsId,
            Type = LayoutNodeType.Tabs,
            Span = columns,
            Children = [.. tabbed.Select(c => new LayoutNode
            {
                Id = ViewIds.Tab(c.Name), Type = LayoutNodeType.Tab, Caption = c.Caption, Children = [ListCollection(c, 1)],
            })],
        });
        return nodes;
    }

    /// <summary>
    /// Adds <c>tab:History</c> (caption "History") with <c>panel:history</c> as the last tab of <c>tabs:Collections</c> — or of the last
    /// root-level tabs container when a fluent view has its own tabs — creating <c>tabs:Collections</c> when there is none. Views that
    /// already place <c>panel:history</c> (or use the ids) are returned unchanged. Layers can remove or move it like any node.
    /// </summary>
    public static ViewDefinition WithHistory(ViewDefinition view) => WithPanelTab(view, ViewIds.HistoryTab, "History", ViewIds.HistoryPanel);

    /// <summary>
    /// Adds <c>tab:Trends</c> (caption "Trends") with <c>panel:trends</c> like <see cref="WithHistory"/>: the detail view of an entity that
    /// trend charts are scoped to (<c>[TrendChart(Scope = .., ScopeEntity = ..)]</c>) shows them filtered to the object.
    /// </summary>
    public static ViewDefinition WithTrends(ViewDefinition view) => WithPanelTab(view, ViewIds.TrendsTab, "Trends", ViewIds.TrendsPanel);

    /// <summary>Adds <c>tab:Attachments</c> (caption "Attachments") with <c>panel:attachments</c> to the detail view of an
    /// <c>[Attachments]</c> entity, like <see cref="WithHistory"/> (before the History tab).</summary>
    public static ViewDefinition WithAttachments(ViewDefinition view) =>
        WithPanelTab(view, ViewIds.AttachmentsTab, "Attachments", ViewIds.AttachmentsPanel);
    /// <summary>
    /// Adds <c>tab:Alarms</c> (caption "Alarms") with <c>panel:alarms</c> like <see cref="WithHistory"/>: the detail view of an entity that
    /// alarm rules are about (<c>[Alarm(Scope = .., ScopeEntity = ..)]</c>, or the entity of a criteria rule) lists the object's alarms.
    /// </summary>
    public static ViewDefinition WithAlarms(ViewDefinition view) => WithPanelTab(view, ViewIds.AlarmsTab, "Alarms", ViewIds.AlarmsPanel);

    /// <summary>
    /// Adds <c>tab:Relations</c> (caption "Relations") with <c>panel:relations</c> like <see cref="WithHistory"/> (after Alarms, before
    /// History): the detail view of an entity that takes part in a declared relation lists its related objects grouped by relation.
    /// </summary>
    public static ViewDefinition WithRelations(ViewDefinition view) =>
        WithPanelTab(view, ViewIds.RelationsTab, "Relations", ViewIds.RelationsPanel);

    /// <summary>
    /// Adds <c>tab:Series</c> (caption "Series") with <c>panel:series</c> like <see cref="WithHistory"/>: the detail view of an entity with
    /// time-series properties (<c>[TimeSeries]</c>, <c>[TimeSeriesRollup]</c>) shows their latest values and charts.
    /// </summary>
    public static ViewDefinition WithSeries(ViewDefinition view) => WithPanelTab(view, ViewIds.SeriesTab, "Series", ViewIds.SeriesPanel);

    private static ViewDefinition WithPanelTab(ViewDefinition view, string tabId, string caption, string panelId)
    {
        if (view.Kind != ViewKind.Detail) return view;
        if (view.Root.Descendants().Any(n => n.Id == panelId || n.Id == tabId)) return view;
        var tab = new LayoutNode
        {
            Id = tabId, Type = LayoutNodeType.Tab, Caption = caption,
            Children = [new LayoutNode { Id = panelId, Type = LayoutNodeType.Panel }],
        };
        var children = view.Root.Children.ToList();
        var index = children.FindIndex(n => n.Id == CollectionTabsId);
        if (index < 0) index = children.FindLastIndex(n => n.Type == LayoutNodeType.Tabs);
        if (index >= 0)
            children[index] = children[index] with { Children = [.. children[index].Children, tab] };
        else if (view.Root.Descendants().Any(n => n.Id == CollectionTabsId))
            return view;
        else
            children.Add(new LayoutNode { Id = CollectionTabsId, Type = LayoutNodeType.Tabs, Span = view.Root.Columns, Children = [tab] });
        return view with { Root = view.Root with { Children = children } };
    }

    private static LayoutNode ListCollection(CollectionDescriptor c, int span) =>
        new() { Id = c.Name, Type = LayoutNodeType.Collection, Display = ViewRules.ListDisplay, Span = span };

    public static ViewDefinition List(EntityDescriptor e) => new()
    {
        Id = ViewIds.For(e.Id, ViewKind.List),
        EntityId = e.Id,
        Kind = ViewKind.List,
        Root = new LayoutNode { Id = ViewIds.Root, Type = LayoutNodeType.Root, Children = ListColumns(e, new HashSet<string>(StringComparer.Ordinal)) },
        Sort = e.Kind == EntityKind.Telemetry && e.TimeIndex >= 0 ? [new ViewSort(e.Members[e.TimeIndex].Name, true)] : [],
    };

    /// <summary>
    /// The default list columns: the visible members, then every bound time-series property (<c>[TimeSeries]</c>, not rollups) as a
    /// hidden latest-value column the user can show from the column chooser (a view lists it visible to opt in, leaves it out to opt out).
    /// </summary>
    public static List<LayoutNode> ListColumns(EntityDescriptor e, IReadOnlySet<string> skip) =>
    [
        .. DefaultMembers(e).Where(m => !skip.Contains(m.Name)).Select(m => new LayoutNode { Id = m.Name, Type = LayoutNodeType.Column }),
        .. e.Series.Where(s => !s.IsRollup && !skip.Contains(s.Name)).Select(s => new LayoutNode { Id = s.Name, Type = LayoutNodeType.Column, Visible = false }),
    ];

    public static ViewDefinition Lookup(EntityDescriptor e) => new()
    {
        Id = ViewIds.For(e.Id, ViewKind.Lookup),
        EntityId = e.Id,
        Kind = ViewKind.Lookup,
        Root = new LayoutNode
        {
            Id = ViewIds.Root, Type = LayoutNodeType.Root, Children = [new LayoutNode { Id = e.Display.Name, Type = LayoutNodeType.Column }],
        },
    };
}
