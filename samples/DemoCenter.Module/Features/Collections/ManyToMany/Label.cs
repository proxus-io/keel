using System.ComponentModel.DataAnnotations;
using Keel;

namespace DemoCenter.Module;

/// <summary>Linked to projects through the hidden link table <c>demo.project_label</c> (<c>[ManyToMany&lt;Label&gt;]</c> on Project).</summary>
[Entity(DisplayMember = nameof(Name), NavigationGroup = "Collections")]
public sealed partial class Label
{
    public Guid Id { get; set; }

    [Required, StringLength(40)]
    public string Name { get; set; } = "";

    [StringLength(20)]
    public string? Color { get; set; }
}
