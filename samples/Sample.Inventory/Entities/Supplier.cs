using System.ComponentModel.DataAnnotations;
using Keel;

namespace Sample.Inventory;

[Entity(DisplayMember = nameof(Name), NavigationGroup = "Purchasing")]
[Collection<PurchaseOrder>(nameof(PurchaseOrder.SupplierId), Name = "Orders")]
public sealed partial class Supplier
{
    public Guid Id { get; set; }

    [StringLength(200)]
    public string Name { get; set; } = "";

    [StringLength(254)]
    public string? Email { get; set; }

    [StringLength(100)]
    public string? Country { get; set; }
}
