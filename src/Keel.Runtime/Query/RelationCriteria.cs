using Keel.Criteria;
using Keel.Metadata;
using Keel.Runtime.Graph;
using Keel.Runtime.Security;

namespace Keel.Runtime.Query;

/// <summary>The resolved end of a <see cref="RelationNode"/> and the related entity.</summary>
public sealed record RelationSubject(RelationEnd End, EntityDescriptor Related);

/// <summary>
/// Shared validation of relation criteria (<see cref="RelationNode"/>) for the SQL compiler, <see cref="CriteriaWalker"/> and the evaluator.
/// In user mode (<c>permissions</c> given) the end must be traversable by the caller (<see cref="GraphRules.CanTraverse"/>, the rule of
/// <c>/api/meta</c> relations, the graph endpoints and MCP); an unknown and an untraversable end fail with the same message
/// (<see cref="KeelQueryException.Inaccessible"/>), so the error is no oracle. System mode (model-declared criteria) checks existence only.
/// </summary>
public static class RelationCriteria
{
    public static RelationSubject Resolve(FieldResolver resolver, EntityDescriptor entity, RelationNode node, EntityPermissions? permissions)
    {
        if (resolver.Registry.FindRelationEnd(entity.Id, node.Relation) is not { } end
            || (permissions is not null && !GraphRules.CanTraverse(permissions.Owner, end))
            || resolver.Registry.Find(end.ToEntityId) is not { Kind: EntityKind.Entity } related
            || entity.Kind != EntityKind.Entity)
            throw KeelQueryException.Inaccessible(node.Relation);
        if (node.Depth is < 1 or > RelationNode.MaxDepth)
            throw new KeelQueryException($"'depth' of relation '{node.Relation}' must be from 1 to {RelationNode.MaxDepth}.");
        if (node.Depth > 1 && !end.Relation.Transitive)
            throw new KeelQueryException($"'depth' {node.Depth} requires a transitive relation; '{node.Relation}' is not transitive.");
        if (Nesting(node) > RelationNode.MaxNesting)
            throw new KeelQueryException($"Relation criteria may be nested at most {RelationNode.MaxNesting} levels.");
        return new RelationSubject(end, related);
    }

    /// <summary>Validates the node (end, depth, nesting, nested <c>where</c> on the related entity).</summary>
    public static void Validate(FieldResolver resolver, EntityDescriptor entity, RelationNode node, EntityPermissions? permissions,
        CriteriaContext context)
    {
        var subject = Resolve(resolver, entity, node, permissions);
        if (node.Where is not null)
            CriteriaWalker.Validate(resolver, subject.Related, node.Where, permissions?.Owner.For(subject.Related), context);
    }

    /// <summary>Relation nodes nested in each other below and including <paramref name="node"/> (0 when there is none).</summary>
    public static int Nesting(CriteriaNode node) => node switch
    {
        RelationNode r => 1 + (r.Where is null ? 0 : Nesting(r.Where)),
        GroupNode g => g.Operands.Count == 0 ? 0 : g.Operands.Max(Nesting),
        NotNode n => Nesting(n.Operand),
        CollectionNode c => c.Where is null ? 0 : Nesting(c.Where),
        HierarchyNode h => h.Where is null ? 0 : Nesting(h.Where),
        _ => 0,
    };

    /// <summary>True when <paramref name="node"/> contains a relation node (anywhere, also nested in collection or tree criteria).</summary>
    public static bool Contains(CriteriaNode node) => Nesting(node) > 0;
}
