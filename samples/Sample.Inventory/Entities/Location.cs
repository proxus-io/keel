using System.ComponentModel.DataAnnotations;
using Keel;

namespace Sample.Inventory;

/// <summary>Kind of a storage <see cref="Location"/>.</summary>
public enum LocationKind
{
    Site = 0,
    Building = 1,
    Zone = 2,
    Aisle = 3,
    Bin = 4,
}

/// <summary>
/// A storage location tree (site → building → zone → aisle → bin): a <see cref="HierarchyAttribute"/> entity. The framework keeps the
/// materialized path, rejects cycles and limits the depth; <see cref="ManagerId"/> supports "everything under the locations I manage"
/// object criteria (<c>Crit.IsDescendantOf(Crit.IsCurrentUser(ManagerId), orSelf: true)</c>).
/// </summary>
[Entity(DisplayMember = nameof(Name))]
[Hierarchy(nameof(ParentId), MaxDepth = 6)]
public sealed partial class Location
{
    public Guid Id { get; set; }

    [StringLength(100)]
    public string Name { get; set; } = "";

    [StringLength(20)]
    public string? Code { get; set; }

    public LocationKind Kind { get; set; }

    [Reference<Location>]
    public Guid? ParentId { get; set; }

    /// <summary>User id of the location's manager (object criteria demo).</summary>
    public Guid? ManagerId { get; set; }
}
