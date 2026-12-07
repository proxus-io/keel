using System.ComponentModel.DataAnnotations;
using Keel;

namespace DemoCenter.Module;

public enum TicketPriority
{
    Low = 0,
    Normal = 1,
    High = 2,
    Critical = 3,
}

public enum TicketStatus
{
    Open = 0,
    InProgress = 1,
    Closed = 2,
}

#region demo:entity
/// <summary>Validation from annotations, [Unique], [RuleCriteria] and <see cref="TicketLogic.Validate"/>; all of it runs on every write.</summary>
[Entity(DisplayMember = nameof(Code), NavigationGroup = "Logic")]
#region demo:rule
[RuleCriteria("""{"field":"EstimateHours","op":"le","value":80}""", Member = nameof(EstimateHours),
    Message = "Split tickets estimated above 80 hours.")]
#endregion
public sealed partial class Ticket
{
    public Guid Id { get; set; }

    #region demo:annotations
    [Required, StringLength(12, MinimumLength = 3)]
    [Unique(Message = "Another ticket already uses this code.")]
    public string Code { get; set; } = "";

    [Required, StringLength(160)]
    public string Title { get; set; } = "";

    [Range(0, 1_000)]
    public int EstimateHours { get; set; }
    #endregion

    public TicketPriority Priority { get; set; } = TicketPriority.Normal;

    public TicketStatus Status { get; set; }

    public DateOnly? DueOn { get; set; }
}
#endregion
