using Keel.Criteria;
using Keel.Metadata;
using Keel.Runtime.Security;

namespace Keel.Runtime.Query;

/// <summary>The resolved subject of a <see cref="HierarchyNode"/>: the tree entity and, for a reference subject, the reference member.</summary>
public sealed record TreeSubject(EntityDescriptor Tree, MemberDescriptor? Reference);

/// <summary>
/// Shared validation of tree criteria (<see cref="HierarchyNode"/>) for the SQL compiler and <see cref="CriteriaWalker"/>. In user mode
/// (<c>permissions</c> given) the relation must be visible to the caller: the tree entity's parent member must be readable (the relation is
/// derived from it) and a reference subject must be a readable member pointing at a readable tree entity; anything else fails like an
/// unknown field (<see cref="KeelQueryException.Inaccessible"/>), so the error is no oracle.
/// </summary>
public static class TreeCriteria
{
    public static TreeSubject Resolve(FieldResolver resolver, EntityDescriptor entity, HierarchyNode node, EntityPermissions? permissions)
    {
        if (node.OrSelf && node.Operator == HierarchyOperator.ChildOf)
            throw new KeelQueryException("'orSelf' is not supported by 'isChildOf'.");
        if (node.Where is null && (node.Node.Kind != OperandKind.String || !Guid.TryParse(node.Node.Text, out _)))
            throw new KeelQueryException($"'{HierarchyNode.OperatorName(node.Operator)}' requires an object id or 'where'.");
        if (node.Field is null)
        {
            if (entity.Hierarchy is null) throw NotATree(entity);
            if (permissions is not null && !permissions.CanReadMember(entity.HierarchyParent!.Index))
                throw KeelQueryException.Inaccessible(entity.HierarchyParent.Name);
            return new TreeSubject(entity, null);
        }
        var field = resolver.Resolve(entity, node.Field, permissions, FieldUsage.Filter);
        if (field.IsReference || field.Root.ReferenceEntityId is not { } targetId || resolver.Registry.Find(targetId) is not { } target)
            throw new KeelQueryException($"Field '{node.Field}' of a tree criteria must be a reference member.");
        if (target.Hierarchy is null) throw NotATree(target);
        if (permissions is not null)
        {
            var tp = permissions.Owner.For(target);
            if (!tp.CanRead || !tp.CanReadMember(target.HierarchyParent!.Index)) throw KeelQueryException.Inaccessible(node.Field);
        }
        return new TreeSubject(target, field.Root);
    }

    /// <summary>The anchor node id (value form).</summary>
    public static Guid AnchorId(HierarchyNode node) => Guid.Parse(node.Node.Text!);

    /// <summary>Validates the node (subject, anchor, nested <c>where</c> on the tree entity).</summary>
    public static void Validate(FieldResolver resolver, EntityDescriptor entity, HierarchyNode node, EntityPermissions? permissions,
        CriteriaContext context)
    {
        var subject = Resolve(resolver, entity, node, permissions);
        if (node.Where is not null)
            CriteriaWalker.Validate(resolver, subject.Tree, node.Where, permissions?.Owner.For(subject.Tree), context);
    }

    /// <summary>True when <paramref name="node"/> contains a tree node (anywhere, also nested in collection criteria).</summary>
    public static bool Contains(CriteriaNode node) => node switch
    {
        HierarchyNode => true,
        GroupNode g => g.Operands.Any(Contains),
        NotNode n => Contains(n.Operand),
        CollectionNode c => c.Where is not null && Contains(c.Where),
        RelationNode r => r.Where is not null && Contains(r.Where),
        _ => false,
    };

    private static KeelQueryException NotATree(EntityDescriptor entity) =>
        new($"'{entity.Caption}' is not a tree entity ([Hierarchy]).");
}
