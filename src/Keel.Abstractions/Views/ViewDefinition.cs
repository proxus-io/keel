namespace Keel.Views;

/// <summary>Kind of a view: list (grid), detail (form) or lookup (reference picker columns).</summary>
public enum ViewKind : byte { List, Detail, Lookup }

/// <summary>Node types of a view layout. Containers: Root, Group, Tabs, Tab. Leaves: Item, Collection, Space, Column, Panel
/// (a framework panel such as <c>panel:history</c>, rendered by the client's panel registry).</summary>
public enum LayoutNodeType : byte { Root, Group, Tabs, Tab, Item, Collection, Space, Column, Panel }

/// <summary>
/// Where a caption came from, which decides how it is localized: <see cref="Default"/> (built from the model: translated through the
/// member/collection keys), <see cref="Code"/> (fluent views and app layers: <c>layout:{viewId}/{nodeId}</c> / <c>view:{viewId}</c> if
/// translated, else the literal) and <see cref="Layer"/> (tenant/role/user diffs: always the literal — the administrator's own text wins). Per-locale captions of a layer
/// (<see cref="LayoutNode.Captions"/>) are picked for the caller's locale before any of these rules.
/// </summary>
public enum CaptionSource : byte { Default, Code, Layer }

/// <summary>
/// One node of a view layout. Ids are unique within a view: member/calculated/collection items and list columns use the member or
/// collection name (<c>Price</c>, <c>Movements</c>); containers are type-prefixed (<c>group:Pricing</c>, <c>tabs:Main</c>,
/// <c>tab:Stock</c>, <c>space:1</c>); the root is <c>$root</c>. Layout props never carry security or storage facts: whether a
/// member reaches a caller is decided after merging by the permission trimmer, and <see cref="ReadOnly"/> can only tighten.
/// </summary>
public sealed record LayoutNode
{
    public required string Id { get; init; }
    public required LayoutNodeType Type { get; init; }
    /// <summary>Group/tab caption; item/column caption override (null = the member's caption).</summary>
    public string? Caption { get; init; }
    /// <summary>Provenance of <see cref="Caption"/> (localization rule).</summary>
    public CaptionSource CaptionSource { get; init; }
    /// <summary>Per-locale captions of a layer (canonical BCP-47 tag → text); <see cref="Caption"/> then holds the fallback (the
    /// <c>en</c> entry, else the first). Null = <see cref="Caption"/> only.</summary>
    public IReadOnlyDictionary<string, string>? Captions { get; init; }
    /// <summary>Group: render the caption (legend).</summary>
    public bool ShowCaption { get; init; } = true;
    /// <summary>Root/group/tab: grid columns (1..4).</summary>
    public int Columns { get; init; } = 1;
    /// <summary>Cells occupied in the parent grid (1..4).</summary>
    public int Span { get; init; } = 1;
    /// <summary>Item: editor alias override.</summary>
    public string? EditorAlias { get; init; }
    /// <summary>Item: shown read-only. Only tightens — it never makes a member writable.</summary>
    public bool ReadOnly { get; init; }
    /// <summary>Collection: <c>inline</c> (aggregated grid) or <c>list</c> (nested list view).</summary>
    public string? Display { get; init; }
    /// <summary>Column: width in px (40..1000).</summary>
    public int? Width { get; init; }
    /// <summary>Column: initially visible (an invisible column stays in the column chooser).</summary>
    public bool Visible { get; init; } = true;
    /// <summary>Column: default footer total over the whole filtered set (computed server-side with the caller's permissions).</summary>
    public Keel.Query.AggregateFunction? Summary { get; init; }
    public IReadOnlyList<LayoutNode> Children { get; init; } = [];

    public bool IsContainer => Type is LayoutNodeType.Root or LayoutNodeType.Group or LayoutNodeType.Tabs or LayoutNodeType.Tab;

    /// <summary>The member/calculated/collection name an item, collection or column refers to (its id); null for containers and spaces.</summary>
    public string? Reference => Type is LayoutNodeType.Item or LayoutNodeType.Collection or LayoutNodeType.Column ? Id : null;

    /// <summary>Depth-first enumeration of this node and its descendants.</summary>
    public IEnumerable<LayoutNode> Descendants()
    {
        yield return this;
        foreach (var child in Children)
            foreach (var d in child.Descendants()) yield return d;
    }
}

/// <summary>A sort of a list view: member name and direction.</summary>
public sealed record ViewSort(string Member, bool Descending);

/// <summary>
/// A view of an entity: id <c>{Module}.{Entity}[.{Name}].{Kind}</c> (see <see cref="ViewIds"/>), the layout tree and, for lists,
/// the initial sort and grouping. Built at startup from defaults, fluent <see cref="EntityViews{T}"/> classes and code layers.
/// </summary>
public sealed record ViewDefinition
{
    public required string Id { get; init; }
    public required string EntityId { get; init; }
    public required ViewKind Kind { get; init; }
    /// <summary>Null for the default view of its kind.</summary>
    public string? Name { get; init; }
    public string? Caption { get; init; }
    /// <summary>Provenance of <see cref="Caption"/> (localization rule).</summary>
    public CaptionSource CaptionSource { get; init; }
    /// <summary>Per-locale captions of a layer (see <see cref="LayoutNode.Captions"/>).</summary>
    public IReadOnlyDictionary<string, string>? Captions { get; init; }
    /// <summary>Detail: the form tree. List/lookup: <see cref="LayoutNode.Children"/> are Column nodes.</summary>
    public required LayoutNode Root { get; init; }
    public IReadOnlyList<ViewSort> Sort { get; init; } = [];
    public string? GroupBy { get; init; }
}

/// <summary>View and node id conventions.</summary>
public static class ViewIds
{
    public const string Root = "$root";
    /// <summary>Pseudo node id addressing view-level props (caption, sort, groupBy) in diffs.</summary>
    public const string View = "$view";
    /// <summary>Placeholder recorded by <c>Rest()</c> in fluent views; replaced by the unplaced members at build time.</summary>
    public const string Rest = "$rest";

    public static string KindSuffix(ViewKind kind) => kind switch
    {
        ViewKind.List => "ListView",
        ViewKind.Detail => "DetailView",
        _ => "LookupListView",
    };

    /// <summary><c>Inventory.Product.DetailView</c>, <c>Inventory.Product.Quick.DetailView</c>.</summary>
    public static string For(string entityId, ViewKind kind, string? name = null) =>
        name is null ? entityId + "." + KindSuffix(kind) : entityId + "." + name + "." + KindSuffix(kind);

    public static string Group(string name) => "group:" + name;
    public static string Tabs(string name) => "tabs:" + name;
    public static string Tab(string name) => "tab:" + name;
    public static string Space(int n) => "space:" + n.ToString(System.Globalization.CultureInfo.InvariantCulture);
    public static string Panel(string name) => "panel:" + name;

    /// <summary>The change history panel (audited entities; trimmed for callers without history access).</summary>
    public const string HistoryPanel = "panel:history";
    public const string HistoryTab = "tab:History";

    /// <summary>The trend charts of telemetry scoped to the object (<c>TrendChart(Scope, ScopeEntity)</c>; trimmed when none is readable).</summary>
    public const string TrendsPanel = "panel:trends";
    public const string TrendsTab = "tab:Trends";

    /// <summary>The attachments of the object (<c>[Attachments]</c> entities; trimmed for callers who may not see them).</summary>
    public const string AttachmentsPanel = "panel:attachments";
    public const string AttachmentsTab = "tab:Attachments";
    /// <summary>The alarms of the object (alarm rules scoped to the entity; trimmed when no rule is visible to the caller).</summary>
    public const string AlarmsPanel = "panel:alarms";
    public const string AlarmsTab = "tab:Alarms";
    /// <summary>The related objects of the object, grouped by relation (entities taking part in declared relations; trimmed when the
    /// caller can traverse none).</summary>
    public const string RelationsPanel = "panel:relations";
    public const string RelationsTab = "tab:Relations";
    /// <summary>The time series of the object (<c>[TimeSeries]</c> entities; trimmed when the caller can read none).</summary>
    public const string SeriesPanel = "panel:series";
    public const string SeriesTab = "tab:Series";

    /// <summary>The panel name of a <c>panel:{name}</c> id.</summary>
    public static string PanelName(string id) => id.StartsWith("panel:", StringComparison.Ordinal) ? id[6..] : id;

    /// <summary>"UnitPrice" → "Unit Price" (default captions of groups and tabs).</summary>
    public static string Words(string name)
    {
        var sb = new System.Text.StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (c == '_') { sb.Append(' '); continue; }
            if (i > 0 && char.IsUpper(c) && (char.IsLower(name[i - 1]) || (i + 1 < name.Length && char.IsLower(name[i + 1]) && char.IsUpper(name[i - 1]))))
                sb.Append(' ');
            sb.Append(c);
        }
        return sb.ToString();
    }
}
