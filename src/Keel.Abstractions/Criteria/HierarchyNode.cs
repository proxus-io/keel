namespace Keel.Criteria;

/// <summary>Tree relation of a <see cref="HierarchyNode"/>.</summary>
public enum HierarchyOperator : byte
{
    /// <summary>The subject lies below the anchor (any depth).</summary>
    DescendantOf,
    /// <summary>The subject lies above the anchor (any depth).</summary>
    AncestorOf,
    /// <summary>The anchor is the subject's parent.</summary>
    ChildOf,
}

/// <summary>
/// A tree criteria over a <see cref="HierarchyAttribute"/> entity (compiled to SQL over the materialized path; never UNKNOWN).
/// <para>The <em>subject</em> is the row itself (<see cref="Field"/> null) or the object a reference member points to (<see cref="Field"/> =
/// a reference member whose target is a tree entity, e.g. <c>"AssetId"</c> on a work order). The <em>anchor</em> is one node
/// (<see cref="Node"/>, a Guid string) or every node matching <see cref="Where"/> (a criteria of the tree entity; e.g. "under any node
/// assigned to the current user"). <see cref="OrSelf"/> includes the anchor itself (not with <see cref="HierarchyOperator.ChildOf"/>).</para>
/// <para>Client criteria see only what the caller may read: the anchor must be readable (an unreadable or missing anchor matches nothing)
/// and a reference subject must be readable; the relation is evaluated over the true tree between those two readable nodes. Permission
/// criteria (roles) are evaluated over the true data. Wire format: <c>{"op":"isDescendantOf","value":"&lt;id&gt;"}</c>,
/// <c>{"field":"AssetId","op":"isDescendantOf","where":{..},"orSelf":true}</c>, <c>{"op":"isAncestorOf","value":".."}</c>,
/// <c>{"op":"isChildOf","value":".."}</c>.</para>
/// </summary>
public sealed record HierarchyNode(string? Field, HierarchyOperator Operator, Operand Node = default, CriteriaNode? Where = null,
    bool OrSelf = false) : CriteriaNode
{
    /// <summary>Wire name of <paramref name="op"/>.</summary>
    public static string OperatorName(HierarchyOperator op) => op switch
    {
        HierarchyOperator.DescendantOf => "isDescendantOf",
        HierarchyOperator.AncestorOf => "isAncestorOf",
        _ => "isChildOf",
    };

    /// <summary>Parses a wire operator name; null when it is not a tree operator.</summary>
    public static HierarchyOperator? ParseOperator(string op) => op switch
    {
        "isDescendantOf" => HierarchyOperator.DescendantOf,
        "isAncestorOf" => HierarchyOperator.AncestorOf,
        "isChildOf" => HierarchyOperator.ChildOf,
        _ => null,
    };
}
