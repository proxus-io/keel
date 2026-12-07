using Keel.Criteria;
using Keel.Metadata;
using Keel.Runtime.Security;

namespace Keel.Runtime.Query;

/// <summary>
/// Validates a criteria tree against metadata: every field resolves (and is readable and filterable when
/// <c>permissions</c> is given), every operator suits the field's type, every operand converts.
/// Uses exactly the checks of the SQL compiler and the evaluator.
/// </summary>
public static class CriteriaWalker
{
    public static void Validate(FieldResolver resolver, EntityDescriptor entity, CriteriaNode node,
        EntityPermissions? permissions, CriteriaContext context)
    {
        switch (node)
        {
            case GroupNode g:
                foreach (var child in g.Operands) Validate(resolver, entity, child, permissions, context);
                break;
            case NotNode n:
                Validate(resolver, entity, n.Operand, permissions, context);
                break;
            case ConstantNode:
                break;
            case CompareNode c:
            {
                var f = resolver.Resolve(entity, c.Field, permissions, FieldUsage.Filter);
                FieldResolver.CheckOperator(f, c.Operator);
                OperandConverter.Convert(c.Value, f, context);
                break;
            }
            case InNode i:
            {
                var f = resolver.Resolve(entity, i.Field, permissions, FieldUsage.Filter);
                FieldResolver.CheckSetOperator(f, between: false);
                foreach (var v in i.Values) OperandConverter.Convert(v, f, context);
                break;
            }
            case BetweenNode b:
            {
                var f = resolver.Resolve(entity, b.Field, permissions, FieldUsage.Filter);
                FieldResolver.CheckSetOperator(f, between: true);
                OperandConverter.Convert(b.Low, f, context);
                OperandConverter.Convert(b.High, f, context);
                break;
            }
            case NullCheckNode n:
                resolver.Resolve(entity, n.Field, permissions, FieldUsage.Filter);
                break;
            case PeriodNode p:
                PeriodRange.Resolve(p, resolver.Resolve(entity, p.Field, permissions, FieldUsage.Filter), context);
                break;
            case CollectionNode c:
            {
                var (_, element) = resolver.ResolveCollection(entity, c.Collection, permissions);
                CheckCount(c);
                if (c.Where is not null)
                    Validate(resolver, element, c.Where, permissions?.Owner.For(element), context);
                break;
            }
            case HierarchyNode h:
                TreeCriteria.Validate(resolver, entity, h, permissions, context);
                break;
            case RelationNode r:
                RelationCriteria.Validate(resolver, entity, r, permissions, context);
                break;
            case InSetNode s:
                Validate(resolver, entity, InSet(s, entity, context), permissions, context);
                break;
            default:
                throw new KeelQueryException("Unsupported criteria node.");
        }
    }

    /// <summary>The expansion of a resolved object set yielding <paramref name="entity"/> objects (<see cref="CriteriaContext.Sets"/>); otherwise the
    /// uniform unknown-set error.</summary>
    public static CriteriaNode InSet(InSetNode node, EntityDescriptor entity, CriteriaContext context) =>
        context.Sets?.Find(node.Set, entity)?.Expansion ?? throw ObjectSets.ObjectSetRules.Inaccessible(node.Set);

    /// <summary>A count comparison is a plain comparison operator (no pattern).</summary>
    public static void CheckCount(CollectionNode c)
    {
        if (c.Operator == CollectionOperator.Count && IsPattern(c.CountOperator))
            throw new KeelQueryException($"Operator '{FieldResolver.OperatorName(c.CountOperator)}' is not supported for a count.");
        if (c.Operator == CollectionOperator.All && c.Where is null)
            throw new KeelQueryException("'all' requires 'where'.");
    }

    /// <summary>True when <paramref name="node"/> contains a collection node (anywhere).</summary>
    public static bool HasCollections(CriteriaNode node) => node switch
    {
        CollectionNode => true,
        GroupNode g => g.Operands.Any(HasCollections),
        NotNode n => HasCollections(n.Operand),
        _ => false,
    };

    /// <summary>All field paths of the root entity referenced by <paramref name="node"/>, in depth-first order (duplicates possible).
    /// Fields inside collection nodes belong to the element entity and are not returned.</summary>
    public static IEnumerable<string> Fields(CriteriaNode node)
    {
        switch (node)
        {
            case GroupNode g:
                foreach (var child in g.Operands)
                    foreach (var f in Fields(child)) yield return f;
                break;
            case NotNode n:
                foreach (var f in Fields(n.Operand)) yield return f;
                break;
            case CompareNode c: yield return c.Field; break;
            case InNode i: yield return i.Field; break;
            case BetweenNode b: yield return b.Field; break;
            case NullCheckNode n: yield return n.Field; break;
            case PeriodNode p: yield return p.Field; break;
        }
    }

    /// <summary>Like-pattern helper shared by SQL and evaluator: true when the operator is a string pattern operator.</summary>
    public static bool IsPattern(CompareOperator op) =>
        op is CompareOperator.Contains or CompareOperator.StartsWith or CompareOperator.EndsWith;
}
