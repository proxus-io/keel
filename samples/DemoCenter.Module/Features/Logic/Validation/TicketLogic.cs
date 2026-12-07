using Keel.Logic;

namespace DemoCenter.Module;

#region demo:validate
/// <summary>Cross-field and object-level rules. Member errors appear on the fields; "" errors above the form.</summary>
public sealed class TicketLogic : EntityLogic<Ticket>
{
    public override void Validate(Ticket ticket, ValidateContext context)
    {
        if (ticket.Priority == TicketPriority.Critical && ticket.DueOn is null)
            context.Error(nameof(Ticket.DueOn), "Critical tickets need a due date.");
        if (context.IsNew && ticket.DueOn is { } due && due < DateOnly.FromDateTime(context.Now.UtcDateTime))
            context.Error(nameof(Ticket.DueOn), "The due date must not be in the past.");
        if (context.IsNew && ticket.Status == TicketStatus.Closed)
            context.Error("A ticket cannot be created closed.");
    }
}
#endregion
