using Keel.Logic;

namespace DemoCenter.Module;

#region demo:logic
/// <summary>Runs for every row of a bulk edit exactly as for a form save: an urgent issue without an assignee fails validation.</summary>
public sealed class IssueLogic : EntityLogic<Issue>
{
    public override ValueTask OnSaving(Issue issue, SaveContext context)
    {
        issue.UpdatedAt = context.Now;
        return ValueTask.CompletedTask;
    }

    public override void Validate(Issue issue, ValidateContext context)
    {
        if (issue.Priority == IssuePriority.Urgent && string.IsNullOrWhiteSpace(issue.Assignee))
            context.Error(nameof(Issue.Priority), "An urgent issue needs an assignee.");
    }
}
#endregion
