using System.ComponentModel.DataAnnotations;
using Keel;

namespace Sample.Inventory;

public enum PurchaseOrderStatus
{
    Draft = 0,
    Ordered = 1,
    Received = 2,
    Cancelled = 3,
    Closed = 4,
}

/// <summary>A purchase order with aggregated lines: lines are created, changed and deleted together with the order (one request,
/// one transaction) and deleted with it. <see cref="OrderTotal"/> is maintained by <see cref="PurchaseOrderLineLogic"/>.</summary>
[Entity(DisplayMember = nameof(Number), NavigationGroup = "Purchasing", Caption = "Purchase Order")]
[Audited]
[Collection<PurchaseOrderLine>(nameof(PurchaseOrderLine.OrderId), Name = "Lines", Aggregated = true)]
public sealed partial class PurchaseOrder
{
    public Guid Id { get; set; }

    /// <summary>Numbered by the server on create (PO-2026-0001, restarting every year per tenant); read-only for clients.</summary>
    [StringLength(20)]
    [AutoNumber("PO-{yyyy}-{0000}")]
    [Unique(Message = "Another purchase order already uses this number.")]
    public string Number { get; set; } = "";

    [Reference<Supplier>]
    public Guid SupplierId { get; set; }

    /// <summary>Owned by <see cref="PurchaseOrderStateMachine"/>: changes through its transitions only.</summary>
    public PurchaseOrderStatus Status { get; set; }

    public DateOnly OrderDate { get; set; }

    /// <summary>Sum of the line totals; maintained by entity logic (read-only for clients).</summary>
    [Member(ReadOnly = true)]
    public decimal OrderTotal { get; set; }

    [StringLength(500)]
    public string? Note { get; set; }

    /// <summary>Goods receipt number, assigned when the order is received (transition Receive); empty before.</summary>
    [StringLength(20)]
    [AutoNumber("GR-{yy}{MM}-{0000}", When = AutoNumberWhen.OnTransition, Transition = "Receive")]
    [Unique(Message = "Another purchase order already uses this receipt number.")]
    public string? ReceiptNumber { get; set; }
}

/// <summary>A part of a <see cref="PurchaseOrder"/> (no navigation entry: edited inline in the order).</summary>
[Entity(DisplayMember = nameof(Id), NavigationGroup = null, Caption = "Purchase Order Line")]
public sealed partial class PurchaseOrderLine
{
    public Guid Id { get; set; }

    [Reference<PurchaseOrder>(OnDelete = DeleteBehavior.Cascade)]
    [Member(Caption = "Order")]
    [Unique(Group = "OrderProduct")]
    public Guid OrderId { get; set; }

    /// <summary>A product appears once per order (composite [Unique]; the error is reported at this member, the last of the key).</summary>
    [Reference<Product>]
    [Unique(Group = "OrderProduct", Message = "This product is already on the order.")]
    public Guid ProductId { get; set; }

    [Range(1, 100_000)]
    public int Quantity { get; set; } = 1;

    [Range(0, 1_000_000)]
    [Member(Caption = "Unit price")]
    public decimal UnitPrice { get; set; }

    [Calculated(nameof(Quantity), nameof(UnitPrice), Caption = "Line total")]
    public decimal LineTotal => Quantity * UnitPrice;
}
