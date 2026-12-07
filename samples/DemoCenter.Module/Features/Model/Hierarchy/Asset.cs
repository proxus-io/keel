using System.ComponentModel.DataAnnotations;
using Keel;

namespace DemoCenter.Module;

/// <summary>Level of a plant <see cref="Asset"/>.</summary>
public enum AssetKind
{
    Site,
    Area,
    Line,
    Equipment,
}

#region demo:entity
/// <summary>
/// A tree: <c>[Hierarchy]</c> names the self-reference that is the parent. Keel keeps a materialized path per row (moves rewrite the
/// whole subtree in the same transaction), rejects cycles, enforces <see cref="HierarchyAttribute.MaxDepth"/> and answers
/// <c>isDescendantOf</c> / <c>isAncestorOf</c> / <c>isChildOf</c> criteria with index range scans.
/// </summary>
[Entity(DisplayMember = nameof(Name), NavigationGroup = "Model")]
[Hierarchy(nameof(ParentId), MaxDepth = 4)]
public sealed partial class Asset
{
    public Guid Id { get; set; }

    [Required, StringLength(120)]
    public string Name { get; set; } = "";

    [StringLength(30)]
    public string? Code { get; set; }

    public AssetKind Kind { get; set; }

    [Reference<Asset>]
    public Guid? ParentId { get; set; }

    /// <summary>The user responsible for this node (and, through the PlantManager role, for everything below it). A user reference: grids,
    /// forms and history show the user's name, and the editor looks up the tenant's users.</summary>
    [UserReference]
    public Guid? ResponsibleId { get; set; }
}
#endregion
