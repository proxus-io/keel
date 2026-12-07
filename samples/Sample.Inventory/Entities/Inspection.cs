using System.ComponentModel.DataAnnotations;
using Keel;

namespace Sample.Inventory;

/// <summary>A warehouse inspection: the sample of an entity with inherited ([EntityBase]) members.</summary>
[Entity(DisplayMember = nameof(Title))]
public sealed partial class Inspection : AuditedEntity
{
    [StringLength(120)]
    public string Title { get; set; } = "";

    [Reference<Warehouse>(OnDelete = DeleteBehavior.SetNull)]
    public Guid? WarehouseId { get; set; }

    public bool Passed { get; set; }

    [StringLength(1000)]
    public string? Remarks { get; set; }

    /// <summary>The inspection report: any file type (downloaded as an attachment, never rendered inline).</summary>
    [File]
    [Member(Caption = "Report")]
    public Guid? ReportId { get; set; }
}
