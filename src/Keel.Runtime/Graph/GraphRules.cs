using Keel.Metadata;
using Keel.Runtime.Security;

namespace Keel.Runtime.Graph;

/// <summary>
/// Which relation ends a caller may traverse (the same rule for <c>/api/meta</c>, the graph endpoints and MCP). An end is traversable when
/// both entities are readable and the structure that carries the edge is readable: the source's reference member (reference and tree
/// relations: listing or following the edge would otherwise reveal that foreign key), or the many-to-many collection
/// (<see cref="EffectivePermissions.CanReadCollection"/>). Object-level rules are applied per hop by the SQL (the neighbor's read predicate).
/// </summary>
public static class GraphRules
{
    public static bool CanTraverse(EffectivePermissions permissions, RelationEnd end)
    {
        var relation = end.Relation;
        var source = permissions.For(relation.SourceEntityId);
        if (!source.CanRead || !permissions.For(relation.TargetEntityId).CanRead) return false;
        return relation.Storage == RelationStorage.Link
            ? relation.Collection is { } c && permissions.CanReadCollection(c)
            : relation.Member is { } m && source.CanReadMember(m.Index);
    }

    /// <summary>The ends of <paramref name="entity"/> the caller may traverse, in model order.</summary>
    public static IEnumerable<RelationEnd> Traversable(ModelRegistry registry, EffectivePermissions permissions, string entity) =>
        registry.RelationEndsOf(entity).Where(e => CanTraverse(permissions, e));

    /// <summary>Whether any relation of the model is traversable by the caller (graph tools are listed only then).</summary>
    public static bool AnyTraversable(ModelRegistry registry, EffectivePermissions permissions) =>
        registry.Relations.Any(r => CanTraverse(permissions, r.End(RelationDirection.Forward)));
}
