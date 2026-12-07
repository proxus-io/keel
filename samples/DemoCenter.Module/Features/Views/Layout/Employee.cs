using System.ComponentModel.DataAnnotations;
using Keel;

namespace DemoCenter.Module;

public enum Department
{
    Engineering = 0,
    Sales = 1,
    Finance = 2,
    Operations = 3,
}

/// <summary>Laid out by <see cref="EmployeeViews"/>; Salary is denied to the Viewer role (member permissions).</summary>
[Entity(DisplayMember = nameof(FullName), NavigationGroup = "Views")]
[Semantic("schema:Person")]
[Collection<Contract>(nameof(Contract.EmployeeId), Name = "Contracts")]
public sealed partial class Employee
{
    public Guid Id { get; set; }

    [Required, StringLength(120)]
    [Semantic("schema:name")]
    public string FullName { get; set; } = "";

    [StringLength(120)]
    [Semantic("schema:email")]
    public string? Email { get; set; }

    [StringLength(30)]
    [Semantic("schema:telephone")]
    public string? Phone { get; set; }

    public Department Department { get; set; }

    [StringLength(80)]
    [Semantic("schema:jobTitle")]
    public string? JobTitle { get; set; }

    public DateOnly HiredOn { get; set; }

    #region demo:salary
    /// <summary>Hidden from the Viewer role by <c>DenyMembers</c>: gone from meta, lists, filters, bodies and exports.</summary>
    [Range(0, 1_000_000)]
    public decimal Salary { get; set; }
    #endregion

    #region demo:photo
    /// <summary>An image file (PNG/JPEG/GIF/WebP, checked from the bytes) of at most 1 MB, shown as a thumbnail.</summary>
    [File(Image = true, MaxBytes = 1_000_000)]
    [Member(Caption = "Photo")]
    public Guid? PhotoId { get; set; }
    #endregion

    [StringLength(1000)]
    public string? Notes { get; set; }
}
