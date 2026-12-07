using System.ComponentModel.DataAnnotations;
using Keel;

namespace Sample.Inventory;

[Entity(DisplayMember = nameof(MovedAt))]
[RuleCriteria("""{"field":"Quantity","op":"ne","value":0}""", Message = "A stock movement must move at least one unit.", Member = nameof(Quantity))]
public sealed partial class StockMovement
{
    public Guid Id { get; set; }

    [Reference<Product>]
    public Guid ProductId { get; set; }

    [Reference<Warehouse>]
    public Guid WarehouseId { get; set; }

    /// <summary>Positive = inbound, negative = outbound.</summary>
    public int Quantity { get; set; }

    public DateTimeOffset MovedAt { get; set; }

    [StringLength(500)]
    public string? Note { get; set; }
}
