using System.ComponentModel.DataAnnotations;
using Keel;

namespace Sample.Inventory;

/// <summary>
/// Something that can be locked. <see cref="LockableLogic"/> and <see cref="LockableActions"/> are written once for this interface; the
/// generator binds them to every implementing entity (<see cref="Tool"/>, <see cref="Forklift"/>) at compile time.
/// </summary>
public interface ILockable
{
    bool Locked { get; set; }
}

/// <summary>A hand tool of the warehouse (lockable, stamped by <see cref="ModifiedStampLogic"/>).</summary>
[Entity(DisplayMember = nameof(Name), NavigationGroup = "Equipment")]
public sealed partial class Tool : ILockable
{
    public Guid Id { get; set; }

    [Required, StringLength(100)]
    public string Name { get; set; } = "";

    public bool Locked { get; set; }

    [Member(ReadOnly = true)]
    public DateTimeOffset? ModifiedAt { get; set; }

    [Member(ReadOnly = true)]
    public Guid? ModifiedBy { get; set; }
}

/// <summary>A forklift (lockable, stamped by <see cref="ModifiedStampLogic"/>).</summary>
[Entity(DisplayMember = nameof(Code), NavigationGroup = "Equipment")]
public sealed partial class Forklift : ILockable
{
    public Guid Id { get; set; }

    [Required, StringLength(20)]
    public string Code { get; set; } = "";

    [Range(0, 100000)]
    public int Hours { get; set; }

    public bool Locked { get; set; }

    [Member(ReadOnly = true)]
    public DateTimeOffset? ModifiedAt { get; set; }

    [Member(ReadOnly = true)]
    public Guid? ModifiedBy { get; set; }
}
