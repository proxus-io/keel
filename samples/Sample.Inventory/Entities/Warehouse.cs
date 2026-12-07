using System.ComponentModel.DataAnnotations;
using Keel;

namespace Sample.Inventory;

[Entity(DisplayMember = nameof(Name))]
public sealed partial class Warehouse
{
    public Guid Id { get; set; }

    [StringLength(100)]
    public string Name { get; set; } = "";

    [StringLength(20)]
    public string Code { get; set; } = "";

    [StringLength(100)]
    public string? City { get; set; }

    /// <summary>Site zone (IANA) of the warehouse: devices and their readings follow it (business time).</summary>
    [TimeZone, StringLength(64)]
    public string? TimeZone { get; set; }

    /// <summary>Work calendar (shifts, production day, holidays) by name.</summary>
    [WorkCalendar, StringLength(64)]
    public string? Calendar { get; set; }
}
