using System.ComponentModel.DataAnnotations;
using Keel;
using Keel.Logic;

namespace DemoCenter.Module;

#region demo:parameters
/// <summary>Parameters of <see cref="TicketActions.Reschedule"/>: the popup form is generated from this class.</summary>
[ParametersObject(Caption = "Reschedule tickets")]
public sealed partial class RescheduleParameters
{
    [Required]
    [Member(Caption = "New due date")]
    public DateOnly? NewDueOn { get; set; }

    [Required, StringLength(200, MinimumLength = 5)]
    public string Reason { get; set; } = "";
}
#endregion

/// <summary>Server actions of <see cref="Ticket"/>; ids <c>Demo.Ticket.{Method}</c>, run through <c>POST /api/actions/{id}</c>.</summary>
public sealed class TicketActions : EntityActions<Ticket>
{
    #region demo:close
    [Action(Caption = "Close", Selection = Selection.Multiple, Icon = "check", Order = 1,
        Confirmation = "Close the selected tickets?",
        TargetCriteria = """{"field":"Status","op":"ne","value":"Closed"}""")]
    public ValueTask Close(ActionContext<Ticket> context)
    {
        foreach (var ticket in context.Targets) ticket.Status = TicketStatus.Closed;
        context.Message = $"{context.Targets.Count} ticket(s) closed.";
        return default;
    }
    #endregion

    #region demo:reschedule
    [Action(Caption = "Reschedule", Selection = Selection.Multiple, Icon = "calendar", Order = 2)]
    public ValueTask Reschedule(ActionContext<Ticket> context, RescheduleParameters parameters)
    {
        foreach (var ticket in context.Targets) ticket.DueOn = parameters.NewDueOn;
        context.Message = $"{context.Targets.Count} ticket(s) moved to {parameters.NewDueOn:yyyy-MM-dd}: {parameters.Reason}";
        return default;
    }
    #endregion
}
