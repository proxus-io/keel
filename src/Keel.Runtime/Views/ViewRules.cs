using Keel.Metadata;
using Keel.Query;
using Keel.Views;

namespace Keel.Runtime.Views;

/// <summary>Structural and value rules of view layouts, shared by fluent views (startup) and diff layers (merge, PUT validation).</summary>
public static class ViewRules
{
    public const int MaxColumns = 4;
    public const int MaxCaptionLength = 200;
    public const int MaxIdLength = 128;
    public const int MaxDepth = 8;
    public const int MinWidth = 40, MaxWidth = 1000;
    public const string InlineDisplay = "inline", ListDisplay = "list";

    /// <summary>1..128 chars of <c>[A-Za-z0-9_.:$-]</c>.</summary>
    public static bool IsValidId(string? id)
    {
        if (id is not { Length: > 0 and <= MaxIdLength }) return false;
        foreach (var c in id)
            if (!(char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or ':' or '$' or '-')) return false;
        return true;
    }

    /// <summary>May a node of type <paramref name="child"/> sit directly under <paramref name="parent"/> in a view of <paramref name="kind"/>?</summary>
    public static bool AllowedUnder(LayoutNodeType child, LayoutNodeType parent, ViewKind kind)
    {
        if (kind != ViewKind.Detail) return parent == LayoutNodeType.Root && child == LayoutNodeType.Column;
        return child switch
        {
            LayoutNodeType.Tab => parent == LayoutNodeType.Tabs,
            LayoutNodeType.Group or LayoutNodeType.Tabs or LayoutNodeType.Item or LayoutNodeType.Collection or LayoutNodeType.Space
                or LayoutNodeType.Panel =>
                parent is LayoutNodeType.Root or LayoutNodeType.Group or LayoutNodeType.Tab,
            _ => false,
        };
    }

    /// <summary>The id a node of this type must have: containers are prefixed, references use the member/collection name.</summary>
    public static string? IdError(LayoutNode node)
    {
        if (!IsValidId(node.Id)) return $"Invalid node id '{Clip(node.Id)}'.";
        var prefix = node.Type switch
        {
            LayoutNodeType.Group => "group:",
            LayoutNodeType.Tabs => "tabs:",
            LayoutNodeType.Tab => "tab:",
            LayoutNodeType.Space => "space:",
            LayoutNodeType.Panel => "panel:",
            _ => null,
        };
        if (node.Type == LayoutNodeType.Root) return node.Id == ViewIds.Root ? null : $"The root id must be '{ViewIds.Root}'.";
        if (prefix is not null)
            return node.Id.Length > prefix.Length && node.Id.StartsWith(prefix, StringComparison.Ordinal) && node.Id.IndexOf(':', prefix.Length) < 0
                ? null : $"A {TypeName(node.Type)} id must look like '{prefix}<name>'.";
        return node.Id.Contains(':', StringComparison.Ordinal) || node.Id.Contains('$', StringComparison.Ordinal)
            ? $"Invalid {TypeName(node.Type)} id '{Clip(node.Id)}'." : null;
    }

    /// <summary>
    /// Items reference a member or calculated member of the entity, collections a collection, columns a member or a bound time-series
    /// property (a latest-value column: no footer total). The message is the same for unknown and (to the caller) unreadable members, so
    /// validation of user layers is no existence oracle.
    /// </summary>
    public static string? ReferenceError(EntityDescriptor entity, LayoutNode node) => node.Type switch
    {
        LayoutNodeType.Item when entity.FindMember(node.Id) is null && entity.FindCalculated(node.Id) is null => UnknownItem(node.Id),
        LayoutNodeType.Column when entity.FindMember(node.Id) is null && !IsSeriesColumn(entity, node.Id) => UnknownItem(node.Id),
        LayoutNodeType.Column when node.Summary is { } fn && IsSeriesColumn(entity, node.Id) =>
            $"Summary '{SummaryName(fn)}' is not supported for column '{Clip(node.Id)}'.",
        LayoutNodeType.Column when node.Summary is { } fn && !SummaryAllowed(entity.FindMember(node.Id)!, fn) =>
            $"Summary '{SummaryName(fn)}' is not supported for column '{Clip(node.Id)}'.",
        LayoutNodeType.Collection when entity.FindCollection(node.Id) is not { } c => UnknownItem(node.Id),
        LayoutNodeType.Panel when !KnownPanels.Contains(node.Id) => UnknownItem(node.Id),
        LayoutNodeType.Collection when node.Display == InlineDisplay && !entity.FindCollection(node.Id)!.IsAggregated =>
            $"Collection '{node.Id}' is not aggregated; it cannot be shown inline.",
        _ => null,
    };

    /// <summary>A list column showing the latest value of a bound (non-rollup) time-series property rather than a member.</summary>
    public static bool IsSeriesColumn(EntityDescriptor entity, string id) =>
        entity.FindMember(id) is null && entity.FindSeries(id) is { IsRollup: false };

    /// <summary>Panels the framework knows (<c>panel:history</c> is trimmed for entities without a readable history, <c>panel:trends</c> when
    /// no trend chart scoped to the entity is readable).</summary>
    public static readonly IReadOnlySet<string> KnownPanels = new HashSet<string>(StringComparer.Ordinal) { ViewIds.HistoryPanel, ViewIds.TrendsPanel, ViewIds.AttachmentsPanel, ViewIds.AlarmsPanel, ViewIds.RelationsPanel, ViewIds.SeriesPanel };

    /// <summary>
    /// May a column show the footer total <paramref name="fn"/>? Count always (reference columns: count only, they show a display
    /// path); sum/avg numeric members; min/max sortable members that are not json/boolean/guid (as the query's aggregate check).
    /// </summary>
    public static bool SummaryAllowed(MemberDescriptor member, AggregateFunction fn) => fn switch
    {
        AggregateFunction.Count => true,
        _ when member.ReferenceEntityId is not null => false,
        AggregateFunction.Sum or AggregateFunction.Avg => member.DataType is DataType.Int32 or DataType.Int64 or DataType.Decimal or DataType.Double,
        _ => member.Sortable && member.DataType is not (DataType.Json or DataType.Boolean or DataType.Guid),
    };

    public static string SummaryName(AggregateFunction fn) => fn switch
    {
        AggregateFunction.Count => "count",
        AggregateFunction.Sum => "sum",
        AggregateFunction.Min => "min",
        AggregateFunction.Max => "max",
        _ => "avg",
    };

    public static AggregateFunction? ParseSummary(string? name) => name switch
    {
        "count" => AggregateFunction.Count,
        "sum" => AggregateFunction.Sum,
        "min" => AggregateFunction.Min,
        "max" => AggregateFunction.Max,
        "avg" => AggregateFunction.Avg,
        _ => null,
    };

    public static string UnknownItem(string id) => $"Unknown item '{Clip(id)}'.";

    /// <summary>Range checks of the layout props (columns, span, width, caption, display, editor alias).</summary>
    public static string? ValueError(LayoutNode node)
    {
        if (node.Columns is < 1 or > MaxColumns) return $"'columns' of '{node.Id}' must be 1..{MaxColumns}.";
        if (node.Span is < 1 or > MaxColumns) return $"'span' of '{node.Id}' must be 1..{MaxColumns}.";
        if (node.Width is { } w && (w < MinWidth || w > MaxWidth)) return $"'width' of '{node.Id}' must be {MinWidth}..{MaxWidth}.";
        if (node.Caption is { Length: > MaxCaptionLength }) return $"'caption' of '{node.Id}' exceeds {MaxCaptionLength} characters.";
        if (node.Display is not (null or InlineDisplay or ListDisplay)) return $"'display' of '{node.Id}' must be 'inline' or 'list'.";
        if (node.EditorAlias is { } alias && !IsValidId(alias)) return $"Invalid 'editorAlias' of '{node.Id}'.";
        return null;
    }

    /// <summary>Validates a whole tree (fluent views): structure, ids, duplicates, references and values. Returns every problem.</summary>
    public static List<string> Validate(EntityDescriptor entity, ViewDefinition view)
    {
        var errors = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Walk(LayoutNode node, LayoutNode? parent, int depth)
        {
            if (depth > MaxDepth) { errors.Add($"Layout nesting exceeds {MaxDepth} levels at '{node.Id}'."); return; }
            if (parent is not null && !AllowedUnder(node.Type, parent.Type, view.Kind))
                errors.Add($"A {TypeName(node.Type)} ('{node.Id}') cannot be placed in a {TypeName(parent.Type)} ('{parent.Id}').");
            if (IdError(node) is { } idError) errors.Add(idError);
            else if (!seen.Add(node.Id)) errors.Add($"Duplicate node id '{node.Id}'.");
            if (ReferenceError(entity, node) is { } refError) errors.Add(refError);
            if (ValueError(node) is { } valueError) errors.Add(valueError);
            if (!node.IsContainer && node.Children.Count > 0) errors.Add($"'{node.Id}' cannot have children.");
            foreach (var child in node.Children) Walk(child, node, depth + 1);
        }
        Walk(view.Root, null, 1);
        foreach (var sort in view.Sort)
            if (entity.FindMember(sort.Member) is not { Sortable: true } m || m.DataType == DataType.Json)
                errors.Add($"Cannot sort by '{sort.Member}'.");
        if (view.GroupBy is { } g && (entity.FindMember(g) is not { Groupable: true } gm || gm.DataType == DataType.Json))
            errors.Add($"Cannot group by '{g}'.");
        if (view.Caption is { Length: > MaxCaptionLength }) errors.Add($"The view caption exceeds {MaxCaptionLength} characters.");
        return errors;
    }

    public static string TypeName(LayoutNodeType type) => type switch
    {
        LayoutNodeType.Root => "root",
        LayoutNodeType.Group => "group",
        LayoutNodeType.Tabs => "tabs",
        LayoutNodeType.Tab => "tab",
        LayoutNodeType.Item => "item",
        LayoutNodeType.Collection => "collection",
        LayoutNodeType.Space => "space",
        LayoutNodeType.Panel => "panel",
        _ => "column",
    };

    public static LayoutNodeType? ParseType(string name) => name switch
    {
        "group" => LayoutNodeType.Group,
        "tabs" => LayoutNodeType.Tabs,
        "tab" => LayoutNodeType.Tab,
        "item" => LayoutNodeType.Item,
        "collection" => LayoutNodeType.Collection,
        "space" => LayoutNodeType.Space,
        "column" => LayoutNodeType.Column,
        "panel" => LayoutNodeType.Panel,
        _ => null,
    };

    internal static string Clip(string? s) => s is null ? "" : s.Length <= 64 ? s : s[..64] + "…";
}
