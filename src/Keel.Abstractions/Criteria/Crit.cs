namespace Keel.Criteria;

/// <summary>Terse builder for criteria in C# (permissions, server code). Prefer generated field constants for names.</summary>
public static class Crit
{
    public static CriteriaNode And(params CriteriaNode[] operands) => new GroupNode(GroupOperator.And, operands);
    public static CriteriaNode Or(params CriteriaNode[] operands) => new GroupNode(GroupOperator.Or, operands);
    public static CriteriaNode Not(CriteriaNode operand) => new NotNode(operand);
    public static CriteriaNode True => ConstantNode.True;
    public static CriteriaNode False => ConstantNode.False;

    public static CriteriaNode Eq(string field, Operand value) => new CompareNode(field, CompareOperator.Eq, value);
    public static CriteriaNode Ne(string field, Operand value) => new CompareNode(field, CompareOperator.Ne, value);
    public static CriteriaNode Lt(string field, Operand value) => new CompareNode(field, CompareOperator.Lt, value);
    public static CriteriaNode Le(string field, Operand value) => new CompareNode(field, CompareOperator.Le, value);
    public static CriteriaNode Gt(string field, Operand value) => new CompareNode(field, CompareOperator.Gt, value);
    public static CriteriaNode Ge(string field, Operand value) => new CompareNode(field, CompareOperator.Ge, value);
    public static CriteriaNode Contains(string field, string value) => new CompareNode(field, CompareOperator.Contains, Operand.Of(value));
    public static CriteriaNode StartsWith(string field, string value) => new CompareNode(field, CompareOperator.StartsWith, Operand.Of(value));
    public static CriteriaNode In(string field, params Operand[] values) => new InNode(field, values);
    public static CriteriaNode Between(string field, Operand low, Operand high) => new BetweenNode(field, low, high);
    public static CriteriaNode IsNull(string field) => new NullCheckNode(field, true);
    public static CriteriaNode IsNotNull(string field) => new NullCheckNode(field, false);
    /// <summary>The member lies in a relative calendar period (resolved per request in the anchor zone; see <see cref="PeriodNode"/>).</summary>
    public static CriteriaNode InPeriod(string field, DatePeriod period, int days = 0) => new PeriodNode(field, period, days);

    /// <summary>Some readable element of <paramref name="collection"/> satisfies <paramref name="where"/> (any element when null).</summary>
    public static CriteriaNode Any(string collection, CriteriaNode? where = null) => new CollectionNode(collection, CollectionOperator.Any, where);
    /// <summary>Every readable element of <paramref name="collection"/> satisfies <paramref name="where"/>.</summary>
    public static CriteriaNode All(string collection, CriteriaNode where) => new CollectionNode(collection, CollectionOperator.All, where);
    /// <summary>The number of readable elements of <paramref name="collection"/> (satisfying <paramref name="where"/>) compared with <paramref name="count"/>.</summary>
    public static CriteriaNode Count(string collection, CompareOperator op, long count, CriteriaNode? where = null) =>
        new CollectionNode(collection, CollectionOperator.Count, where, op, count);

    /// <summary>The row lies below node <paramref name="node"/> of its tree (<paramref name="orSelf"/>: or is that node).</summary>
    public static CriteriaNode IsDescendantOf(Guid node, bool orSelf = false) =>
        new HierarchyNode(null, HierarchyOperator.DescendantOf, Operand.Of(node), OrSelf: orSelf);
    /// <summary>The row lies below some node matching <paramref name="where"/> (a criteria of the tree entity).</summary>
    public static CriteriaNode IsDescendantOf(CriteriaNode where, bool orSelf = false) =>
        new HierarchyNode(null, HierarchyOperator.DescendantOf, Where: where, OrSelf: orSelf);
    /// <summary>The object referenced by <paramref name="referenceField"/> (a reference to a tree entity) lies below node <paramref name="node"/>.</summary>
    public static CriteriaNode IsDescendantOf(string referenceField, Guid node, bool orSelf = false) =>
        new HierarchyNode(referenceField, HierarchyOperator.DescendantOf, Operand.Of(node), OrSelf: orSelf);
    /// <summary>The object referenced by <paramref name="referenceField"/> lies below some node matching <paramref name="where"/>.</summary>
    public static CriteriaNode IsDescendantOf(string referenceField, CriteriaNode where, bool orSelf = false) =>
        new HierarchyNode(referenceField, HierarchyOperator.DescendantOf, Where: where, OrSelf: orSelf);
    /// <summary>The row lies above node <paramref name="node"/> of its tree (<paramref name="orSelf"/>: or is that node).</summary>
    public static CriteriaNode IsAncestorOf(Guid node, bool orSelf = false) =>
        new HierarchyNode(null, HierarchyOperator.AncestorOf, Operand.Of(node), OrSelf: orSelf);
    /// <summary>The row is a direct child of node <paramref name="node"/>.</summary>
    public static CriteriaNode IsChildOf(Guid node) => new HierarchyNode(null, HierarchyOperator.ChildOf, Operand.Of(node));

    /// <summary>Some readable object related along end <paramref name="relation"/> satisfies <paramref name="where"/> (any when null).</summary>
    public static CriteriaNode Related(string relation, CriteriaNode? where = null, int depth = 1) =>
        new RelationNode(relation, RelationOperator.Any, where, depth);
    /// <summary>No readable object related along end <paramref name="relation"/> satisfies <paramref name="where"/> (none at all when null).</summary>
    public static CriteriaNode NotRelated(string relation, CriteriaNode? where = null, int depth = 1) =>
        new RelationNode(relation, RelationOperator.None, where, depth);

    /// <summary>The row is one of the objects of the named object set (resolved and secured per caller on the server).</summary>
    public static CriteriaNode InSet(string set) => new InSetNode(set);

    /// <summary><c>field = currentUserId</c>.</summary>
    public static CriteriaNode IsCurrentUser(string field) => Eq(field, Operand.Var(CriteriaVariables.CurrentUserId));
}
