using Keel.Criteria;
using Keel.Metadata;
using Keel.Views;

namespace Keel.Runtime.ObjectSets;

/// <summary>
/// Shape rules of object sets shared by the store, the REST endpoints, code sets and the resolver: names, captions, limits, the target
/// entity of a traversal, the expansion of a set into criteria on its target entity and the top-level <see cref="InSetNode"/> rule.
/// </summary>
public static class ObjectSetRules
{
    /// <summary>Traversal steps of one set.</summary>
    public const int MaxSteps = 2;
    public const int MaxCaptionLength = 200;
    public const int MaxCaptions = 8;
    public const int MaxSort = 4;
    /// <summary>Stored definition JSON (criteria, traversal, sort, captions).</summary>
    public const int MaxDefinitionBytes = 16 * 1024;
    public const int MaxPersonalSets = 100;
    public const int MaxTenantSets = 200;

    /// <summary>The single message for an unknown set, a set the caller may not see and a set the caller's permissions cannot evaluate.</summary>
    public static KeelQueryException Inaccessible(string name) =>
        new($"Unknown or inaccessible object set '{(name.Length > InSetNode.MaxNameLength ? name[..InSetNode.MaxNameLength] + "…" : name)}'.");

    /// <summary>Null when <paramref name="name"/> is a valid set name: a letter, then letters, digits, <c>_ . -</c>; at most 80 characters.</summary>
    public static string? NameError(string? name)
    {
        if (string.IsNullOrEmpty(name)) return "The name is required.";
        if (name.Length > InSetNode.MaxNameLength) return $"The name exceeds {InSetNode.MaxNameLength} characters.";
        if (!char.IsAsciiLetter(name[0]) || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-'))
            return "The name must start with a letter and contain only letters, digits, '_', '.' and '-'.";
        return null;
    }

    /// <summary>Null when <paramref name="caption"/> is a valid caption (1..200 characters, no control characters).</summary>
    public static string? CaptionError(string? caption)
    {
        if (string.IsNullOrWhiteSpace(caption)) return "The caption is required.";
        if (caption.Length > MaxCaptionLength) return $"The caption exceeds {MaxCaptionLength} characters.";
        return caption.Any(char.IsControl) ? "The caption must not contain control characters." : null;
    }

    /// <summary>
    /// The relation ends of <paramref name="traverse"/> starting at <paramref name="entity"/> (existence only: permissions are checked when
    /// the expansion is compiled for a caller). Null when a step is unknown, has the wrong direction or leaves the PostgreSQL entities.
    /// </summary>
    public static IReadOnlyList<RelationEnd>? Ends(ModelRegistry registry, EntityDescriptor entity, IReadOnlyList<ObjectSetStep> traverse)
    {
        if (traverse.Count > MaxSteps) return null;
        var ends = new List<RelationEnd>(traverse.Count);
        var current = entity;
        foreach (var step in traverse)
        {
            if (registry.FindRelationEnd(current.Id, step.Relation) is not { } end) return null;
            if ((step.Direction == ObjectSetDirection.Out && !end.IsForward) || (step.Direction == ObjectSetDirection.In && end.IsForward)) return null;
            if (registry.Find(end.ToEntityId) is not { Kind: EntityKind.Entity } next) return null;
            ends.Add(end);
            current = next;
        }
        return ends;
    }

    /// <summary>The final entity of a traversal from <paramref name="entity"/>, or null (see <see cref="Ends"/>).</summary>
    public static EntityDescriptor? Target(ModelRegistry registry, EntityDescriptor entity, IReadOnlyList<ObjectSetStep> traverse) =>
        Ends(registry, entity, traverse) is { } ends ? ends.Count == 0 ? entity : registry.Find(ends[^1].ToEntityId) : null;

    /// <summary>
    /// The set as criteria on its target entity. Without traversal: <paramref name="criteria"/> (TRUE when null). With steps
    /// <c>S -e1-&gt; X -e2-&gt; T</c>: <c>{relation: inverse(e2), any, where: {relation: inverse(e1), any, where: criteria}}</c> — so every hop is a
    /// secured relation criteria (per-hop read predicate, an unreadable object is never traversed through).
    /// </summary>
    public static CriteriaNode Expand(IReadOnlyList<RelationEnd> ends, CriteriaNode? criteria)
    {
        var node = IsEmpty(criteria) ? null : criteria;
        foreach (var end in ends)
        {
            var inverse = end.Relation.End(end.IsForward ? RelationDirection.Inverse : RelationDirection.Forward);
            node = new RelationNode(inverse.Name, RelationOperator.Any, node);
        }
        return node ?? ConstantNode.True;
    }

    private static bool IsEmpty(CriteriaNode? node) => node is null or GroupNode { Operands.Count: 0 } or ConstantNode { Value: true };

    /// <summary>
    /// The set names referenced by <paramref name="node"/>, which may use <see cref="InSetNode"/> only in its top-level AND / OR / NOT
    /// structure (a set inside collection, tree or relation criteria would be evaluated on another entity: 400).
    /// </summary>
    public static IReadOnlyList<string> References(CriteriaNode? node)
    {
        var names = new List<string>();
        if (node is not null) Collect(node, names, top: true);
        return names;
    }

    private static void Collect(CriteriaNode node, List<string> names, bool top)
    {
        switch (node)
        {
            case InSetNode s:
                if (!top) throw new KeelQueryException("'inSet' is allowed only in the top-level and / or / not structure of a filter.");
                if (!names.Contains(s.Set, StringComparer.Ordinal)) names.Add(s.Set);
                break;
            case GroupNode g:
                foreach (var o in g.Operands) Collect(o, names, top);
                break;
            case NotNode n:
                Collect(n.Operand, names, top);
                break;
            case CollectionNode { Where: { } w }:
                Collect(w, names, top: false);
                break;
            case RelationNode { Where: { } w }:
                Collect(w, names, top: false);
                break;
            case HierarchyNode { Where: { } w }:
                Collect(w, names, top: false);
                break;
        }
    }

    /// <summary>True when <paramref name="node"/> contains an <see cref="InSetNode"/> anywhere.</summary>
    public static bool Contains(CriteriaNode? node) => node switch
    {
        InSetNode => true,
        GroupNode g => g.Operands.Any(Contains),
        NotNode n => Contains(n.Operand),
        CollectionNode c => Contains(c.Where),
        RelationNode r => Contains(r.Where),
        HierarchyNode h => Contains(h.Where),
        _ => false,
    };

    /// <summary><paramref name="node"/> with every top-level <see cref="InSetNode"/> replaced by <paramref name="expansion"/> of its name.</summary>
    public static CriteriaNode Substitute(CriteriaNode node, Func<string, CriteriaNode> expansion) => node switch
    {
        InSetNode s => expansion(s.Set),
        GroupNode g => new GroupNode(g.Operator, [.. g.Operands.Select(o => Substitute(o, expansion))]),
        NotNode n => new NotNode(Substitute(n.Operand, expansion)),
        _ => node,
    };
}
