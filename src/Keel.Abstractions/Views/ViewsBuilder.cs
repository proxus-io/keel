namespace Keel.Views;

/// <summary>A view recorded by <see cref="ViewsBuilder"/>: strings only; resolved and validated against the model at startup.</summary>
public sealed record ViewSpec(ViewKind Kind, string? Name, string? Caption, LayoutNode Root, IReadOnlyList<ViewSort> Sort, string? GroupBy,
    IReadOnlyList<string> Excluded, bool HasRest);

/// <summary>Records the views of one entity (<see cref="EntityViews{T}.Configure"/>). Configuring a view again replaces it.</summary>
public sealed partial class ViewsBuilder
{
    private readonly List<ViewSpec> _specs = [];

    public IReadOnlyList<ViewSpec> Specs => _specs;

    /// <summary>The default detail view.</summary>
    public ViewsBuilder Detail(Action<DetailBuilder> configure) => Detail(null, configure);

    /// <summary>A detail view; <paramref name="name"/> null = the default one, otherwise a named view (<c>?view=</c>).</summary>
    public ViewsBuilder Detail(string? name, Action<DetailBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var builder = new DetailBuilder(new ViewState(), isRoot: true);
        configure(builder);
        return Add(new ViewSpec(ViewKind.Detail, name, builder.CaptionText, builder.Build(ViewIds.Root, LayoutNodeType.Root, null, true, 1),
            [], null, [.. builder.State.Excluded], builder.State.HasRest));
    }

    public ViewsBuilder List(Action<ListBuilder> configure) => List(null, configure);

    public ViewsBuilder List(string? name, Action<ListBuilder> configure) => AddList(ViewKind.List, name, configure);

    /// <summary>The lookup (reference picker) columns.</summary>
    public ViewsBuilder Lookup(Action<ListBuilder> configure) => AddList(ViewKind.Lookup, null, configure);

    private ViewsBuilder AddList(ViewKind kind, string? name, Action<ListBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var builder = new ListBuilder();
        configure(builder);
        return Add(builder.Build(kind, name));
    }

    private ViewsBuilder Add(ViewSpec spec)
    {
        _specs.RemoveAll(s => s.Kind == spec.Kind && s.Name == spec.Name);
        _specs.Add(spec);
        return this;
    }
}

/// <summary>State shared by the builders of one view.</summary>
internal sealed class ViewState
{
    public readonly List<string> Excluded = [];
    public bool HasRest;
    public int Spaces;
}

/// <summary>Builds a detail layout container (the root, a group or a tab).</summary>
public sealed class DetailBuilder
{
    private readonly List<LayoutNode> _children = [];
    private readonly bool _isRoot;
    private int? _columns;

    internal DetailBuilder(ViewState state, bool isRoot)
    {
        State = state;
        _isRoot = isRoot;
    }

    internal ViewState State { get; }
    internal string? CaptionText { get; private set; }

    /// <summary>The view caption (root) or the container caption (group/tab).</summary>
    public DetailBuilder Caption(string caption) { CaptionText = caption; return this; }

    /// <summary>Grid columns of this container (1..4; default 2).</summary>
    public DetailBuilder Columns(int columns) { _columns = columns; return this; }

    public DetailBuilder Item(string member, int span = 1, string? caption = null, string? editorAlias = null, bool readOnly = false)
    {
        _children.Add(new LayoutNode
        {
            Id = member, Type = LayoutNodeType.Item, Span = span, Caption = caption, EditorAlias = editorAlias, ReadOnly = readOnly,
        });
        return this;
    }

    public DetailBuilder Items(params string[] members)
    {
        foreach (var m in members) Item(m);
        return this;
    }

    public DetailBuilder Group(string name, Action<DetailBuilder> configure, string? caption = null, bool showCaption = true, int span = 4)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var builder = new DetailBuilder(State, isRoot: false);
        configure(builder);
        _children.Add(builder.Build(ViewIds.Group(name), LayoutNodeType.Group, caption ?? builder.CaptionText ?? ViewIds.Words(name), showCaption, span));
        return this;
    }

    public DetailBuilder Tabs(string name, Action<TabsBuilder> configure, int span = 4)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var tabs = new TabsBuilder(State);
        configure(tabs);
        _children.Add(new LayoutNode { Id = ViewIds.Tabs(name), Type = LayoutNodeType.Tabs, Span = span, Children = [.. tabs.Tabs] });
        return this;
    }

    /// <summary>A collection: <paramref name="display"/> <c>inline</c> (aggregated grid) or <c>list</c> (nested list); null = by kind.</summary>
    public DetailBuilder Collection(string name, string? display = null, int span = 4)
    {
        _children.Add(new LayoutNode { Id = name, Type = LayoutNodeType.Collection, Display = display, Span = span });
        return this;
    }

    public DetailBuilder Space(int span = 1)
    {
        _children.Add(new LayoutNode { Id = ViewIds.Space(++State.Spaces), Type = LayoutNodeType.Space, Span = span });
        return this;
    }

    /// <summary>Places every visible member and collection not placed elsewhere in this view, in default order.</summary>
    public DetailBuilder Rest()
    {
        State.HasRest = true;
        _children.Add(new LayoutNode { Id = ViewIds.Rest, Type = LayoutNodeType.Space });
        return this;
    }

    /// <summary>Members or collections <see cref="Rest"/> (also the implicit one of default views) must not place.</summary>
    public DetailBuilder Exclude(params string[] names)
    {
        State.Excluded.AddRange(names);
        return this;
    }

    internal LayoutNode Build(string id, LayoutNodeType type, string? caption, bool showCaption, int span) => new()
    {
        Id = id,
        Type = type,
        Caption = _isRoot ? null : caption,
        ShowCaption = showCaption,
        Columns = _columns ?? 2,
        Span = span,
        Children = [.. _children],
    };
}

/// <summary>Builds the tabs of a tabs container.</summary>
public sealed class TabsBuilder
{
    private readonly ViewState _state;
    internal readonly List<LayoutNode> Tabs = [];

    internal TabsBuilder(ViewState state) => _state = state;

    public TabsBuilder Tab(string name, Action<DetailBuilder> configure, string? caption = null)
    {
        ArgumentNullException.ThrowIfNull(configure);
        var builder = new DetailBuilder(_state, isRoot: false);
        configure(builder);
        Tabs.Add(builder.Build(ViewIds.Tab(name), LayoutNodeType.Tab, caption ?? builder.CaptionText ?? ViewIds.Words(name), true, 4));
        return this;
    }
}

/// <summary>Builds list or lookup columns, initial sort and grouping.</summary>
public sealed class ListBuilder
{
    private readonly List<LayoutNode> _columns = [];
    private readonly List<ViewSort> _sort = [];
    private readonly List<string> _excluded = [];
    private string? _caption, _groupBy;
    private bool _rest;

    public ListBuilder Caption(string caption) { _caption = caption; return this; }

    public ListBuilder Columns(params string[] members)
    {
        foreach (var m in members) Column(m);
        return this;
    }

    /// <summary>A column; <paramref name="summary"/> declares a default footer total (users can change it in their variants).</summary>
    public ListBuilder Column(string member, int? width = null, string? caption = null, bool visible = true, Keel.Query.AggregateFunction? summary = null)
    {
        _columns.Add(new LayoutNode { Id = member, Type = LayoutNodeType.Column, Width = width, Caption = caption, Visible = visible, Summary = summary });
        return this;
    }

    public ListBuilder SortBy(string member, bool desc = false)
    {
        _sort.Clear();
        _sort.Add(new ViewSort(member, desc));
        return this;
    }

    public ListBuilder ThenBy(string member, bool desc = false)
    {
        _sort.Add(new ViewSort(member, desc));
        return this;
    }

    public ListBuilder GroupBy(string member) { _groupBy = member; return this; }

    /// <summary>Appends every visible member not listed elsewhere, in default order (implicit at the end of default views).</summary>
    public ListBuilder Rest()
    {
        _rest = true;
        _columns.Add(new LayoutNode { Id = ViewIds.Rest, Type = LayoutNodeType.Space });
        return this;
    }

    public ListBuilder Exclude(params string[] members)
    {
        _excluded.AddRange(members);
        return this;
    }

    internal ViewSpec Build(ViewKind kind, string? name) => new(kind, name, _caption,
        new LayoutNode { Id = ViewIds.Root, Type = LayoutNodeType.Root, Children = [.. _columns] }, [.. _sort], _groupBy, [.. _excluded], _rest);
}
