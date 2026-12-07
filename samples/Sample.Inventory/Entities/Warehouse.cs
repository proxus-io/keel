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
}
