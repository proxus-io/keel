using Keel.Metadata;
using Keel.Views;

namespace Keel.Runtime.Views;

/// <summary>
/// Turns the specs recorded by <see cref="ViewsBuilder"/> into <see cref="ViewDefinition"/>s: resolves <c>Rest()</c> (implicit at the
/// end of default views), fills default collection displays and validates the result (<see cref="ViewRules.Validate"/>). Problems
/// are collected, not thrown, so startup reports all of them at once.
/// </summary>
public static class FluentViews
{
    public static ViewDefinition? Resolve(EntityDescriptor e, ViewSpec spec, List<string> errors)
    {
        var where = spec.Name is null ? $"{e.Id} {ViewIds.KindSuffix(spec.Kind)}" : $"{e.Id} view '{spec.Name}'";
        if (spec.Name is not null && !IsValidName(spec.Name))
        {
            errors.Add($"{where}: the view name must be a C# identifier other than ListView, DetailView or LookupListView.");
            return null;
        }
        if (spec.Kind == ViewKind.Lookup && spec.Name is not null)
        {
            errors.Add($"{where}: lookup views cannot be named.");
            return null;
        }
        var skip = new HashSet<string>(spec.Excluded, StringComparer.Ordinal);
        foreach (var n in spec.Root.Descendants()) if (n.Id != ViewIds.Rest) skip.Add(n.Id);
        var root = AsCode(spec.Root);
        var implicitRest = spec.Name is null && !spec.HasRest;
        if (implicitRest) root = root with { Children = [.. root.Children, new LayoutNode { Id = ViewIds.Rest, Type = LayoutNodeType.Space }] };
        root = Expand(e, spec.Kind, root, skip);
        var view = new ViewDefinition
        {
            Id = ViewIds.For(e.Id, spec.Kind, spec.Name),
            EntityId = e.Id,
            Kind = spec.Kind,
            Name = spec.Name,
            Caption = spec.Caption,
            CaptionSource = CaptionSource.Code,
            Root = root,
            Sort = spec.Sort,
            GroupBy = spec.GroupBy,
        };
        var problems = ViewRules.Validate(e, view);
        foreach (var p in problems) errors.Add($"{where}: {p}");
        return problems.Count == 0 ? view : null;
    }

    /// <summary>Replaces the first <c>$rest</c> placeholder with the unplaced members (later ones vanish) and fills collection displays.</summary>
    private static LayoutNode Expand(EntityDescriptor e, ViewKind kind, LayoutNode node, HashSet<string> skip)
    {
        if (node.Type == LayoutNodeType.Collection && node.Display is null)
            return node with { Display = e.FindCollection(node.Id) is { IsAggregated: true } ? ViewRules.InlineDisplay : ViewRules.ListDisplay };
        if (!node.IsContainer) return node;
        var children = new List<LayoutNode>(node.Children.Count);
        foreach (var child in node.Children)
        {
            if (child.Id != ViewIds.Rest)
            {
                children.Add(Expand(e, kind, child, skip));
                continue;
            }
            var rest = kind == ViewKind.Detail ? DefaultViewBuilder.DetailItems(e, node.Columns, skip) : DefaultViewBuilder.ListColumns(e, skip);
            foreach (var r in rest)
                foreach (var d in r.Descendants()) skip.Add(d.Id);
            children.AddRange(rest);
        }
        return node with { Children = children };
    }

    /// <summary>Captions written in code are <see cref="CaptionSource.Code"/> (translated through <c>layout:</c> keys).</summary>
    private static LayoutNode AsCode(LayoutNode node) =>
        node with { CaptionSource = CaptionSource.Code, Children = [.. node.Children.Select(AsCode)] };

    private static bool IsValidName(string name)
    {
        if (name.Length is 0 or > 64 || !char.IsAsciiLetter(name[0])) return false;
        foreach (var c in name)
            if (!char.IsAsciiLetterOrDigit(c) && c != '_') return false;
        return name is not ("ListView" or "DetailView" or "LookupListView");
    }
}
