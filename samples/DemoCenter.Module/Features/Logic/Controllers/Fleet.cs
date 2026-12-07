using System.ComponentModel.DataAnnotations;
using Keel;

namespace DemoCenter.Module;

#region demo:interface
/// <summary>
/// Anything that can be locked. <see cref="LockableLogic"/> and <see cref="LockableActions"/> are written once against this interface;
/// the generator binds them to every implementing [Entity] (<see cref="Vehicle"/>, <see cref="Tool"/>) at compile time.
/// </summary>
public interface ILockable
{
    bool Locked { get; set; }
}
#endregion

#region demo:entities
/// <summary>A fleet vehicle: lockable (interface logic + actions) and stamped by <see cref="StampModifiedLogic"/> (global logic).</summary>
[Entity(DisplayMember = nameof(Plate), NavigationGroup = "Logic")]
public sealed partial class Vehicle : ILockable
{
    public Guid Id { get; set; }

    [Required, StringLength(20)]
    public string Plate { get; set; } = "";

    [StringLength(60)]
    public string? Model { get; set; }

    [Range(0, 2_000_000)]
    public int Mileage { get; set; }

    public bool Locked { get; set; }

    [Member(ReadOnly = true)]
    public DateTimeOffset? ModifiedAt { get; set; }

    [Member(ReadOnly = true)]
    public Guid? ModifiedBy { get; set; }
}

/// <summary>A workshop tool: another <see cref="ILockable"/>, so it gets the same logic and actions as <see cref="Vehicle"/>.</summary>
[Entity(DisplayMember = nameof(Name), NavigationGroup = "Logic")]
public sealed partial class Tool : ILockable
{
    public Guid Id { get; set; }

    [Required, StringLength(80)]
    public string Name { get; set; } = "";

    [StringLength(40)]
    public string? SerialNo { get; set; }

    public bool Locked { get; set; }

    [Member(ReadOnly = true)]
    public DateTimeOffset? ModifiedAt { get; set; }

    [Member(ReadOnly = true)]
    public Guid? ModifiedBy { get; set; }
}
#endregion
