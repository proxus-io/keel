using System.ComponentModel.DataAnnotations;
using Keel;

namespace DemoCenter.Module;

public enum IssueStatus
{
    Open = 0,
    InProgress = 1,
    Resolved = 2,
    Closed = 3,
}

public enum IssuePriority
{
    Low = 0,
    Normal = 1,
    High = 2,
    Urgent = 3,
}

#region demo:issue
/// <summary>
/// Bulk edit: select rows in the list, "Edit selected", pick Status / Priority / Assignee / Due date. Every row is saved like a form
/// save (IssueLogic, validation, audit with the reason, live events). Key, read-only (UpdatedAt) and file members are never offered.
/// </summary>
[Entity(DisplayMember = nameof(Title), NavigationGroup = "Lists")]
[Audited]
#region demo:attachments
// Any number of files per issue: limits in C#, capped by Keel:Attachments; types are sniffed from the bytes. Who may read the issue
// sees its attachments, who may write it adds / removes them (audited on the issue); the viewer role is denied them (DenyAttachments).
[Attachments(MaxCount = 10, MaxBytes = 5 * 1024 * 1024, Accept = "image/png;image/jpeg;image/gif;image/webp;application/pdf;text/plain;.txt;.csv;.log")]
#endregion
#region demo:kanban
// Two boards over plain enums: a move saves the member like a form save (If-Match, IssueLogic, audit). The clerk cannot write Priority,
// so the priority board is read-only for them; locked issues refuse every drop.
[Kanban(nameof(Status), CardMembers = [nameof(Priority), nameof(Assignee), nameof(DueOn)], WipLimits = ["InProgress:3"])]
[Kanban(nameof(Priority), Name = "ByPriority", CardMembers = [nameof(Status), nameof(Assignee)])]
#endregion
public sealed partial class Issue
{
    public Guid Id { get; set; }

    [Required, StringLength(120)]
    public string Title { get; set; } = "";

    public IssueStatus Status { get; set; }

    public IssuePriority Priority { get; set; } = IssuePriority.Normal;

    [StringLength(60)]
    public string? Assignee { get; set; }

    public DateOnly? DueOn { get; set; }

    /// <summary>Locked issues are readable but not writable for the clerk (object-level write deny): bulk edit skips them.</summary>
    public bool Locked { get; set; }

    [Member(ReadOnly = true)]
    public DateTimeOffset? UpdatedAt { get; set; }
}
#endregion
