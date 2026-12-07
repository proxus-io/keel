using Keel.Metadata;
using Keel.Views;

namespace Keel.Runtime.Views;

/// <summary>One diff layer: its kind (<c>app</c>, <c>tenant</c>, <c>role</c>, <c>user</c>), scope (role name, user id, file) and ops per view id.</summary>
public sealed record ViewLayer(string Layer, string Scope, IReadOnlyDictionary<string, IReadOnlyList<ViewOp>> Ops);

/// <summary>An op that was skipped (or, for <see cref="ViewMergeCodes.Remapped"/>, applied to a renamed member).</summary>
public sealed record ViewMergeIssue(string Layer, string Scope, string ViewId, int OpIndex, string Op, string Code, string Message);

public static class ViewMergeCodes
{
    public const string UnknownView = "UnknownView", UnknownNode = "UnknownNode", UnknownMember = "UnknownMember",
        DuplicateId = "DuplicateId", InvalidParent = "InvalidParent", ForbiddenProp = "ForbiddenProp", InvalidValue = "InvalidValue",
        Remapped = "Remapped";
}

public sealed record ViewMergeResult(IReadOnlyDictionary<string, ViewDefinition> Views, IReadOnlyList<ViewMergeIssue> Issues);

/// <summary>
/// Applies diff layers to views (pure and deterministic: the same inputs always give the same output). Ops that do not fit the
/// current base — an orphaned anchor after a model change, a duplicate id, a forbidden prop — are skipped and reported, never
/// thrown; later ops still apply. Ids of members renamed with <c>[RenamedFrom]</c> are remapped. The merge never looks at
/// permissions: trimming happens afterwards (<see cref="ViewTrimmer"/>), so no diff can widen what a caller receives.
/// </summary>
public static class ViewMerger
{
    /// <summary>Merges <paramref name="layers"/> in order over <paramref name="views"/>; returns only the views a layer touched.</summary>
    public static ViewMergeResult Merge(ModelRegistry registry, IReadOnlyDictionary<string, ViewDefinition> views, IReadOnlyList<ViewLayer> layers)
    {
        var issues = new List<ViewMergeIssue>();
        var result = new Dictionary<string, ViewDefinition>(StringComparer.Ordinal);
        foreach (var layer in layers)
        {
            foreach (var (viewId, ops) in layer.Ops.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                var current = result.TryGetValue(viewId, out var merged) ? merged : views.TryGetValue(viewId, out var baseView) ? baseView : null;
                if (current is null || registry.Find(current.EntityId) is not { } entity)
                {
                    issues.Add(new(layer.Layer, layer.Scope, viewId, -1, "", ViewMergeCodes.UnknownView, $"Unknown view '{ViewRules.Clip(viewId)}'."));
                    continue;
                }
                result[viewId] = Apply(entity, current, ops, (i, op, code, message) =>
                    issues.Add(new(layer.Layer, layer.Scope, viewId, i, op, code, message)),
                    layer.Layer == "app" ? CaptionSource.Code : CaptionSource.Layer);
            }
        }
        return new(result, issues);
    }

    /// <summary>Applies one view's ops; <paramref name="report"/> receives (op index, op kind, code, message) for every skipped op.</summary>
    public static ViewDefinition Apply(EntityDescriptor entity, ViewDefinition view, IReadOnlyList<ViewOp> ops, Action<int, string, string, string> report,
        CaptionSource source = CaptionSource.Code)
    {
        var state = new MergeState(entity, view, source);
        for (var i = 0; i < ops.Count; i++)
        {
            var op = ops[i];
            var index = i;
            var error = state.Apply(op, (code, message) => report(index, op.Kind, code, message));
            if (error is { } e) report(i, op.Kind, e.Code, e.Message);
        }
        return state.Freeze();
    }

    private sealed class MNode(LayoutNode node)
    {
        public LayoutNode Node { get; set; } = node;
        public List<MNode> Children { get; } = [];
        public MNode? Parent { get; set; }
        public LayoutNodeType Type => Node.Type;
        public string Id => Node.Id;
    }

    private readonly record struct Failure(string Code, string Message);

    private sealed class MergeState
    {
        private readonly EntityDescriptor _entity;
        private readonly ViewDefinition _view;
        private readonly Dictionary<string, MNode> _index = new(StringComparer.Ordinal);
        private readonly MNode _root;
        private readonly CaptionSource _source;
        private string? _caption;
        private IReadOnlyDictionary<string, string>? _captions;
        private CaptionSource _captionSource;
        private IReadOnlyList<ViewSort> _sort;
        private string? _groupBy;

        public MergeState(EntityDescriptor entity, ViewDefinition view, CaptionSource source)
        {
            _entity = entity;
            _view = view;
            _source = source;
            _caption = view.Caption;
            _captions = view.Captions;
            _captionSource = view.CaptionSource;
            _sort = view.Sort;
            _groupBy = view.GroupBy;
            _root = Thaw(view.Root, null);
        }

        private MNode Thaw(LayoutNode node, MNode? parent)
        {
            var m = new MNode(node with { Children = [] }) { Parent = parent };
            _index[node.Id] = m;
            foreach (var c in node.Children) m.Children.Add(Thaw(c, m));
            return m;
        }

        public ViewDefinition Freeze() => _view with { Caption = _caption, Captions = _captions, CaptionSource = _captionSource, Sort = _sort, GroupBy = _groupBy, Root = Freeze(_root) };

        private static LayoutNode Freeze(MNode m) => m.Node with { Children = [.. m.Children.Select(Freeze)] };

        public Failure? Apply(ViewOp op, Action<string, string> info) => op switch
        {
            InsertAfterOp a => InsertAfter(a, info),
            InsertFirstOp f => InsertFirst(f, info),
            MoveOp m => Move(m, info),
            RemoveOp r => Find(r.Id, info) is not { } n ? Unknown(r.Id) : n == _root ? Root() : Detach(n, unindex: true),
            ReplaceOp r => Replace(r, info),
            SetPropOp s => SetProp(s, info),
            _ => new Failure(ViewMergeCodes.InvalidValue, "Unsupported op."),
        };

        /// <summary>Resolves a node id; an unprefixed id of a member renamed with [RenamedFrom] resolves to the member's current name.</summary>
        private MNode? Find(string id, Action<string, string> info)
        {
            if (_index.TryGetValue(id, out var node)) return node;
            if (Renamed(id) is { } current && _index.TryGetValue(current, out node))
            {
                info(ViewMergeCodes.Remapped, $"'{id}' was renamed to '{current}'.");
                return node;
            }
            return null;
        }

        private string? Renamed(string id)
        {
            if (id.Contains(':', StringComparison.Ordinal) || id.StartsWith('$')) return null;
            foreach (var m in _entity.Members)
                if (m.RenamedFrom.Contains(id, StringComparer.Ordinal)) return m.Name;
            return null;
        }

        private static Failure Unknown(string id) => new(ViewMergeCodes.UnknownNode, $"Unknown node '{ViewRules.Clip(id)}'.");
        private static Failure Root() => new(ViewMergeCodes.InvalidParent, "The root cannot be moved, removed or replaced.");

        private Failure? InsertAfter(InsertAfterOp op, Action<string, string> info)
        {
            if (Find(op.Anchor, info) is not { } anchor) return Unknown(op.Anchor);
            if (anchor.Parent is not { } parent) return Root();
            if (Build(op.Node, parent, null, info, out var node) is { } error) return error;
            Attach(node!, parent, parent.Children.IndexOf(anchor) + 1);
            return null;
        }

        private Failure? InsertFirst(InsertFirstOp op, Action<string, string> info)
        {
            if (Find(op.Parent, info) is not { } parent) return Unknown(op.Parent);
            if (Build(op.Node, parent, null, info, out var node) is { } error) return error;
            Attach(node!, parent, 0);
            return null;
        }

        private Failure? Replace(ReplaceOp op, Action<string, string> info)
        {
            if (Find(op.Id, info) is not { } target) return Unknown(op.Id);
            if (target.Parent is not { } parent) return Root();
            if (Build(op.Node, parent, target, info, out var node) is { } error) return error;
            // readOnly only tightens: a replacement of the same item keeps an inherited read-only flag.
            if (node!.Id == target.Id && target.Node.ReadOnly) node.Node = node.Node with { ReadOnly = true };
            var at = parent.Children.IndexOf(target);
            Detach(target, unindex: true);
            Attach(node, parent, at);
            return null;
        }

        private Failure? Move(MoveOp op, Action<string, string> info)
        {
            if (Find(op.Id, info) is not { } node) return Unknown(op.Id);
            if (node == _root) return Root();
            var parent = node.Parent!;
            if (op.Parent is not null)
            {
                if (Find(op.Parent, info) is not { } target) return Unknown(op.Parent);
                parent = target;
            }
            for (var p = parent; p is not null; p = p.Parent)
                if (p == node) return new(ViewMergeCodes.InvalidParent, $"'{node.Id}' cannot be moved into its own subtree.");
            if (!ViewRules.AllowedUnder(node.Type, parent.Type, _view.Kind))
                return new(ViewMergeCodes.InvalidParent, $"A {ViewRules.TypeName(node.Type)} cannot be placed in '{parent.Id}'.");
            MNode? after = null;
            if (op.After is not null)
            {
                after = Find(op.After, info);
                if (after is null || after.Parent != parent || after == node)
                    return new(ViewMergeCodes.UnknownNode, $"'{ViewRules.Clip(op.After)}' is not a child of '{parent.Id}'.");
            }
            if (Depth(parent) + Height(node) > ViewRules.MaxDepth)
                return new(ViewMergeCodes.InvalidValue, $"Layout nesting exceeds {ViewRules.MaxDepth} levels.");
            Detach(node, unindex: false);
            Attach(node, parent, after is null ? 0 : parent.Children.IndexOf(after) + 1);
            return null;
        }

        private Failure? SetProp(SetPropOp op, Action<string, string> info)
        {
            if (op.Id == ViewIds.View) return SetViewProp(op);
            if (Find(op.Id, info) is not { } node) return Unknown(op.Id);
            var n = node.Node;
            var v = op.Value;
            LayoutNode? next = (op.Prop, n.Type) switch
            {
                ("caption", not (LayoutNodeType.Root or LayoutNodeType.Space)) => v.Kind == ViewPropKind.Null ? n with { Caption = null, Captions = null }
                    : v.Kind is ViewPropKind.String or ViewPropKind.Captions ? n with { Caption = v.String, Captions = v.Captions, CaptionSource = _source } : null,
                ("showCaption", LayoutNodeType.Group or LayoutNodeType.Tab or LayoutNodeType.Root) =>
                    v.Kind == ViewPropKind.Boolean ? n with { ShowCaption = v.Boolean } : null,
                ("columns", LayoutNodeType.Root or LayoutNodeType.Group or LayoutNodeType.Tab) =>
                    v.Kind == ViewPropKind.Number && v.Number is >= 1 and <= ViewRules.MaxColumns ? n with { Columns = (int)v.Number } : null,
                ("span", not (LayoutNodeType.Root or LayoutNodeType.Tab or LayoutNodeType.Column)) =>
                    v.Kind == ViewPropKind.Number && v.Number is >= 1 and <= ViewRules.MaxColumns ? n with { Span = (int)v.Number } : null,
                ("editorAlias", LayoutNodeType.Item) => v.Kind == ViewPropKind.Null ? n with { EditorAlias = null }
                    : v.Kind == ViewPropKind.String ? n with { EditorAlias = v.String } : null,
                // readOnly only tightens: false is accepted and ignored.
                ("readOnly", LayoutNodeType.Item) => v.Kind == ViewPropKind.Boolean ? n with { ReadOnly = n.ReadOnly || v.Boolean } : null,
                ("display", LayoutNodeType.Collection) => v.Kind == ViewPropKind.String ? n with { Display = v.String } : null,
                ("width", LayoutNodeType.Column) => v.Kind == ViewPropKind.Null ? n with { Width = null }
                    : v.Kind == ViewPropKind.Number && v.Number is >= ViewRules.MinWidth and <= ViewRules.MaxWidth ? n with { Width = (int)v.Number } : null,
                ("visible", LayoutNodeType.Column) => v.Kind == ViewPropKind.Boolean ? n with { Visible = v.Boolean } : null,
                ("summary", LayoutNodeType.Column) => v.Kind == ViewPropKind.Null ? n with { Summary = null }
                    : v.Kind == ViewPropKind.String && ViewRules.ParseSummary(v.String) is { } fn ? n with { Summary = fn } : null,
                _ => n,
            };
            if (ReferenceEquals(next, n) && !IsLayoutProp(op.Prop))
                return new(ViewMergeCodes.ForbiddenProp, $"'{ViewRules.Clip(op.Prop)}' cannot be changed by a view diff.");
            if (ReferenceEquals(next, n))
                return new(ViewMergeCodes.ForbiddenProp, $"'{op.Prop}' does not apply to a {ViewRules.TypeName(n.Type)}.");
            if (next is null || ViewRules.ValueError(next) is not null || ViewRules.ReferenceError(_entity, next) is not null)
                return new(ViewMergeCodes.InvalidValue, $"Invalid value of '{op.Prop}' for '{n.Id}'.");
            node.Node = next;
            return null;
        }

        private static bool IsLayoutProp(string prop) =>
            prop is "caption" or "showCaption" or "columns" or "span" or "editorAlias" or "readOnly" or "display" or "width" or "visible" or "summary";

        private Failure? SetViewProp(SetPropOp op)
        {
            var v = op.Value;
            switch (op.Prop)
            {
                case "caption" when v.Kind == ViewPropKind.Null
                                    || (v.Kind is ViewPropKind.String or ViewPropKind.Captions && v.String!.Length <= ViewRules.MaxCaptionLength):
                    _caption = v.String;
                    _captions = v.Captions;
                    _captionSource = _source;
                    return null;
                case "sort" when _view.Kind != ViewKind.Detail && v.Kind is ViewPropKind.Sort or ViewPropKind.Null:
                    var sort = v.Sort ?? [];
                    if (sort.Count > 16 || sort.Any(s => _entity.FindMember(s.Member) is not { Sortable: true } m || m.DataType == DataType.Json))
                        return new(ViewMergeCodes.InvalidValue, "Invalid 'sort'.");
                    _sort = sort;
                    return null;
                case "groupBy" when _view.Kind == ViewKind.List && v.Kind is ViewPropKind.String or ViewPropKind.Null:
                    if (v.String is { } g && (_entity.FindMember(g) is not { Groupable: true } gm || gm.DataType == DataType.Json))
                        return new(ViewMergeCodes.InvalidValue, "Invalid 'groupBy'.");
                    _groupBy = v.String;
                    return null;
                case "caption" or "sort" or "groupBy":
                    return new(ViewMergeCodes.InvalidValue, $"Invalid value of '{op.Prop}'.");
                default:
                    return new(ViewMergeCodes.ForbiddenProp, $"'{ViewRules.Clip(op.Prop)}' cannot be changed by a view diff.");
            }
        }

        /// <summary>Validates an inserted/replacing subtree under <paramref name="parent"/>; ids inside <paramref name="replacing"/> may be reused.</summary>
        private Failure? Build(LayoutNode node, MNode parent, MNode? replacing, Action<string, string> info, out MNode? built)
        {
            built = null;
            var freed = new HashSet<string>(StringComparer.Ordinal);
            if (replacing is not null) Collect(replacing, freed);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            if (Check(node, parent.Type, Depth(parent) + 1, freed, seen, info, out var checkedNode) is { } error) return error;
            built = ToMutable(checkedNode!);
            return null;
        }

        private Failure? Check(LayoutNode node, LayoutNodeType parentType, int depth, HashSet<string> freed, HashSet<string> seen,
            Action<string, string> info, out LayoutNode? result)
        {
            result = null;
            if (depth > ViewRules.MaxDepth) return new(ViewMergeCodes.InvalidValue, $"Layout nesting exceeds {ViewRules.MaxDepth} levels.");
            if (node.Type == LayoutNodeType.Root || !ViewRules.AllowedUnder(node.Type, parentType, _view.Kind))
                return new(ViewMergeCodes.InvalidParent, $"A {ViewRules.TypeName(node.Type)} cannot be placed in a {ViewRules.TypeName(parentType)}.");
            if (ViewRules.IdError(node) is { } idError) return new(ViewMergeCodes.InvalidValue, idError);
            if (node.Reference is not null && ViewRules.ReferenceError(_entity, node) is not null && Renamed(node.Id) is { } current)
            {
                info(ViewMergeCodes.Remapped, $"'{node.Id}' was renamed to '{current}'.");
                node = node with { Id = current };
            }
            if (node.Type == LayoutNodeType.Collection && node.Display is null)
                node = node with { Display = _entity.FindCollection(node.Id) is { IsAggregated: true } ? ViewRules.InlineDisplay : ViewRules.ListDisplay };
            if (ViewRules.ReferenceError(_entity, node) is { } refError)
                return new(refError.StartsWith("Unknown", StringComparison.Ordinal) ? ViewMergeCodes.UnknownMember : ViewMergeCodes.InvalidValue, refError);
            if ((_index.ContainsKey(node.Id) && !freed.Contains(node.Id)) || !seen.Add(node.Id))
                return new(ViewMergeCodes.DuplicateId, $"Duplicate node id '{node.Id}'.");
            if (ViewRules.ValueError(node) is { } valueError) return new(ViewMergeCodes.InvalidValue, valueError);
            if (!node.IsContainer && node.Children.Count > 0) return new(ViewMergeCodes.InvalidValue, $"'{node.Id}' cannot have children.");
            var children = new List<LayoutNode>(node.Children.Count);
            foreach (var c in node.Children)
            {
                if (Check(c, node.Type, depth + 1, freed, seen, info, out var child) is { } error) return error;
                children.Add(child!);
            }
            result = node with { Children = children, CaptionSource = _source };
            return null;
        }

        private static void Collect(MNode n, HashSet<string> ids)
        {
            ids.Add(n.Id);
            foreach (var c in n.Children) Collect(c, ids);
        }

        private static MNode ToMutable(LayoutNode node)
        {
            var m = new MNode(node with { Children = [] });
            foreach (var c in node.Children)
            {
                var child = ToMutable(c);
                child.Parent = m;
                m.Children.Add(child);
            }
            return m;
        }

        private void Attach(MNode node, MNode parent, int at)
        {
            node.Parent = parent;
            parent.Children.Insert(Math.Clamp(at, 0, parent.Children.Count), node);
            Index(node);
        }

        private void Index(MNode n)
        {
            _index[n.Id] = n;
            foreach (var c in n.Children) Index(c);
        }

        private Failure? Detach(MNode node, bool unindex)
        {
            node.Parent!.Children.Remove(node);
            node.Parent = null;
            if (unindex) Unindex(node);
            return null;
        }

        private void Unindex(MNode n)
        {
            _index.Remove(n.Id);
            foreach (var c in n.Children) Unindex(c);
        }

        private static int Depth(MNode n)
        {
            var d = 1;
            for (var p = n.Parent; p is not null; p = p.Parent) d++;
            return d;
        }

        private static int Height(MNode n) => 1 + (n.Children.Count == 0 ? 0 : n.Children.Max(Height));
    }
}
