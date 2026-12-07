using System.ComponentModel.DataAnnotations;
using Keel;

namespace DemoCenter.Module;

#region demo:entity
/// <summary>[Audited]: every change is written to the hash-chained audit log in the commit transaction (History tab).</summary>
[Entity(DisplayMember = nameof(Title), NavigationGroup = "Data")]
[Audited]
#region demo:importable
// Contracts are never imported: no Import button, no import routes for this entity.
[Importable(false)]
#endregion
public sealed partial class Contract
{
    public Guid Id { get; set; }

    [Required, StringLength(120)]
    public string Title { get; set; } = "";

    [Reference<Employee>]
    public Guid EmployeeId { get; set; }

    /// <summary>Denied to the Clerk role: the history shows that it changed, never the values.</summary>
    [Range(0, 1_000_000)]
    public decimal Fee { get; set; }

    public DateOnly StartsOn { get; set; }

    public DateOnly? EndsOn { get; set; }

    #region demo:file
    /// <summary>Any file up to 2 MB (PDF or text), downloadable from the form.</summary>
    [File(MaxBytes = 2_000_000, Accept = ".pdf;.txt")]
    [Member(Caption = "Signed copy")]
    public Guid? DocumentId { get; set; }
    #endregion
}
#endregion
