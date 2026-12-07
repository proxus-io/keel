using Keel.Criteria;

namespace Keel.Runtime.Security;

/// <summary>Constant folding for criteria: flattens nested groups, removes neutral constants, folds to TRUE/FALSE.</summary>
public static class CriteriaSimplifier
{
    public static CriteriaNode And(IEnumerable<CriteriaNode> operands) => Simplify(new GroupNode(GroupOperator.And, [.. operands]));
    public static CriteriaNode Or(IEnumerable<CriteriaNode> operands) => Simplify(new GroupNode(GroupOperator.Or, [.. operands]));
    public static CriteriaNode Not(CriteriaNode operand) => Simplify(new NotNode(operand));

    /// <summary>
    /// Two-valued "<paramref name="node"/> IS TRUE": the result is TRUE exactly where <paramref name="node"/> is TRUE and FALSE where it
    /// is FALSE or UNKNOWN (SQL NULL), expressed with ordinary criteria nodes so SQL and the in-memory evaluator agree. A comparison
    /// whose field may be NULL (<paramref name="mayBeNull"/>, e.g. a nullable member or a reference path) gets an <c>isNotNull</c> guard;
    /// operands are never NULL (NULL literals are rejected, variables always have a value). Used for object denies, which must match
    /// only where their criteria are TRUE: <c>NOT deny</c> alone would also hide rows whose deny field is NULL.
    /// </summary>
    public static CriteriaNode IsTrue(CriteriaNode node, Func<string, bool> mayBeNull) => Simplify(Truth(node, true, mayBeNull));

    private static CriteriaNode Truth(CriteriaNode node, bool wanted, Func<string, bool> mayBeNull)
    {
        switch (node)
        {
            case ConstantNode c:
                return c.Value == wanted ? ConstantNode.True : ConstantNode.False;
            case NullCheckNode n:
                return wanted ? n : n with { IsNull = !n.IsNull };
            case NotNode n:
                return Truth(n.Operand, !wanted, mayBeNull);
            case HierarchyNode or RelationNode or InSetNode:
                return wanted ? node : new NotNode(node); // never UNKNOWN (EXISTS)
            case GroupNode g:
                // IS TRUE distributes over AND/OR; IS FALSE swaps them (De Morgan).
                var op = wanted ? g.Operator : g.Operator == GroupOperator.And ? GroupOperator.Or : GroupOperator.And;
                return new GroupNode(op, [.. g.Operands.Select(o => Truth(o, wanted, mayBeNull))]);
            default:
                var field = node switch
                {
                    CompareNode c => c.Field,
                    InNode i => i.Field,
                    BetweenNode b => b.Field,
                    PeriodNode p => p.Field,
                    _ => throw new ArgumentException($"Unsupported criteria node {node.GetType().Name}.", nameof(node)),
                };
                var leaf = wanted ? node : new NotNode(node);
                return mayBeNull(field) ? new GroupNode(GroupOperator.And, [new NullCheckNode(field, false), leaf]) : leaf;
        }
    }

    public static CriteriaNode Simplify(CriteriaNode node)
    {
        switch (node)
        {
            case NotNode n:
                var inner = Simplify(n.Operand);
                return inner switch
                {
                    ConstantNode c => c.Value ? ConstantNode.False : ConstantNode.True,
                    NotNode nn => nn.Operand, // NOT NOT x = x also under three-valued logic
                    _ => ReferenceEquals(inner, n.Operand) ? n : new NotNode(inner),
                };
            case GroupNode g:
                var isAnd = g.Operator == GroupOperator.And;
                var list = new List<CriteriaNode>(g.Operands.Count);
                foreach (var child in g.Operands)
                {
                    var s = Simplify(child);
                    if (s is ConstantNode c)
                    {
                        if (c.Value == isAnd) continue;                 // neutral element
                        return isAnd ? ConstantNode.False : ConstantNode.True; // absorbing element
                    }
                    if (s is GroupNode sg && sg.Operator == g.Operator) list.AddRange(sg.Operands);
                    else list.Add(s);
                }
                return list.Count switch
                {
                    0 => isAnd ? ConstantNode.True : ConstantNode.False,
                    1 => list[0],
                    _ => new GroupNode(g.Operator, list),
                };
            default:
                return node;
        }
    }
}
