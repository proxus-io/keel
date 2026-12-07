using System.ComponentModel.DataAnnotations;
using Keel;

namespace DemoCenter.Module;

#region demo:machine
/// <summary>
/// Relations are the references and collections the model already has; the attributes only name them. <c>installedIn</c> (to the line,
/// containment), <c>feeds</c> (machine to machine, transitive: a material flow) and <c>documentedBy</c> (the many-to-many to manuals).
/// <c>Relation = ""</c> keeps a reference out of the graph (the cost center is bookkeeping, not structure). The graph API, the Relations
/// tab and the explorer check every hop against the caller's permissions.
/// </summary>
[Entity(DisplayMember = nameof(Name), NavigationGroup = "Model")]
[ManyToMany<MachineManual>(Name = "Manuals", Relation = "documentedBy", Inverse = "documents", RelationCaption = "Documented by",
    InverseCaption = "Documents")]
public sealed partial class Machine
{
    public Guid Id { get; set; }

    [Required, StringLength(120)]
    public string Name { get; set; } = "";

    [Required, StringLength(30)]
    public string Code { get; set; } = "";

    [Reference<Facility>(Relation = "installedIn", Inverse = "machines", RelationCaption = "Installed in", InverseCaption = "Machines",
        Containment = true)]
    public Guid LineId { get; set; }

    [Reference<Machine>(Relation = "feeds", Inverse = "fedBy", RelationCaption = "Feeds", InverseCaption = "Fed by", Transitive = true)]
    public Guid? FeedsId { get; set; }

    [Reference<Facility>(Relation = "")]
    public Guid? CostCenterId { get; set; }
}
#endregion

/// <summary>A manual; linked to machines through <c>Machine.Manuals</c> (relation <c>documentedBy</c>, inverse <c>documents</c>).</summary>
[Entity(DisplayMember = nameof(Title), NavigationGroup = "Model")]
public sealed partial class MachineManual
{
    public Guid Id { get; set; }

    [Required, StringLength(160)]
    public string Title { get; set; } = "";

    [StringLength(20)]
    public string? Revision { get; set; }
}
