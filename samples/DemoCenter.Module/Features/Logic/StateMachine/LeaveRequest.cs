using System.ComponentModel.DataAnnotations;
using Keel;

namespace DemoCenter.Module;

public enum LeaveStatus
{
    Draft = 0,
    Submitted = 1,
    Approved = 2,
    Rejected = 3,
}

/// <summary>Status changes only through <see cref="LeaveRequestStateMachine"/> transitions (direct writes are 403).</summary>
[Entity(DisplayMember = nameof(Title), NavigationGroup = "Logic")]
#region demo:kanban
// A board over the state member: a move runs the transition (guards, RequireReason, DenyAction); illegal moves are refused.
[Kanban(nameof(Status), CardMembers = [nameof(EmployeeId), nameof(FromDate), nameof(Days)], WipLimits = ["Submitted:4"])]
#endregion
public sealed partial class LeaveRequest
{
    public Guid Id { get; set; }

    [Required, StringLength(120)]
    public string Title { get; set; } = "";

    [Reference<Employee>]
    public Guid EmployeeId { get; set; }

    public DateOnly FromDate { get; set; }

    [Range(0, 60)]
    public int Days { get; set; }

    public LeaveStatus Status { get; set; }
}
