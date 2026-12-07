using Keel;

namespace DemoCenter.Module;

#region demo:business-rule
/// <summary>A business rule over a PostgreSQL entity: every open ticket past its due date has an active alarm; it clears when the ticket is
/// closed or rescheduled (evaluated on each change through the outbox, and periodically for the date).</summary>
[Alarm("Overdue", AlarmCondition.Criteria, Caption = "Overdue ticket", Severity = AlarmSeverity.Warning, Roles = [DemoRoles.Manager],
    Criteria = """{"and":[{"field":"DueOn","op":"lt","var":"today"},{"field":"Status","op":"ne","value":"Closed"}]}""",
    Message = "{scope} \"{Title}\" was due on {DueOn}")]
public sealed partial class Ticket;
#endregion
