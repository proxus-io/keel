namespace Keel;

/// <summary>
/// Makes an <see cref="EntityAttribute"/> class a tree (ISA-95 style asset hierarchies: Site → Area → Line → Cell → Equipment). The named
/// member is the parent reference: a <c>Guid?</c> with <c>[Reference&lt;TheSameEntity&gt;]</c> (null = a root). The framework keeps a
/// materialized path per row (hidden column <c>tree_path</c>) in the commit transaction of every write that goes through a session (API,
/// actions, import, seeds, server code): inserts, reparenting (the whole subtree moves in the same transaction), cycle rejection (moving a
/// node under itself or one of its descendants is a validation error) and the <see cref="MaxDepth"/> limit. Deleting follows the parent
/// reference's <see cref="ReferenceAttribute{TTarget}.OnDelete"/> (default Restrict: a node with children cannot be deleted).
/// Criteria gain <c>isDescendantOf</c> / <c>isAncestorOf</c> / <c>isChildOf</c> (also in role object criteria: "all assets under site X").
/// Problems are the generator error KEEL035.
/// </summary>
/// <example><code>
/// [Entity, Hierarchy(nameof(ParentId))]
/// public partial class Asset
/// {
///     public Guid Id { get; set; }
///     public string Name { get; set; } = "";
///     [Reference&lt;Asset&gt;] public Guid? ParentId { get; set; }
/// }
/// </code></example>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class HierarchyAttribute(string parentMember) : Attribute
{
    /// <summary>Default <see cref="MaxDepth"/>.</summary>
    public const int DefaultMaxDepth = 16;
    /// <summary>Largest allowed <see cref="MaxDepth"/> (the path of a node at depth 64 is 2113 characters and still fits a btree index entry).</summary>
    public const int MaxAllowedDepth = 64;

    /// <summary>The parent reference member (<c>nameof(ParentId)</c>).</summary>
    public string ParentMember { get; } = parentMember;

    /// <summary>Maximum number of levels (a root is level 1). Writes that would create a deeper node fail validation. 1..64, default 16.</summary>
    public int MaxDepth { get; set; } = DefaultMaxDepth;
}
