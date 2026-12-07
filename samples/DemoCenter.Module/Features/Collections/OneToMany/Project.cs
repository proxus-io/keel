using System.ComponentModel.DataAnnotations;
using Keel;

namespace DemoCenter.Module;

#region demo:entity
/// <summary>Master-detail declared on the parent: a one-to-many collection (inverse reference) and a many-to-many to labels.</summary>
[Entity(DisplayMember = nameof(Name), NavigationGroup = "Collections")]
[Collection<ProjectTask>(nameof(ProjectTask.ProjectId), Name = "Tasks", Order = 1)]
#region demo:labels
[ManyToMany<Label>(Name = "Labels", Order = 2)]
#endregion
public sealed partial class Project
{
    public Guid Id { get; set; }

    [Required, StringLength(120)]
    public string Name { get; set; } = "";

    public DateOnly? Deadline { get; set; }

    [StringLength(500)]
    public string? Description { get; set; }
}

/// <summary>An element of <see cref="Project"/>'s Tasks collection; deleting a project deletes its tasks.</summary>
[Entity(DisplayMember = nameof(Title), NavigationGroup = "Collections")]
public sealed partial class ProjectTask
{
    public Guid Id { get; set; }

    [Reference<Project>(OnDelete = DeleteBehavior.Cascade)]
    public Guid ProjectId { get; set; }

    [Required, StringLength(160)]
    public string Title { get; set; } = "";

    public bool Done { get; set; }

    public DateOnly? DueOn { get; set; }
}
#endregion
