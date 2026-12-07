using System.ComponentModel.DataAnnotations;
using Keel;

namespace DemoCenter.Module;

#region demo:entity
/// <summary>Aggregated lines: created, changed and deleted with the invoice in one request and one transaction (inline grid).</summary>
[Entity(DisplayMember = nameof(Number), NavigationGroup = "Collections")]
[Collection<InvoiceLine>(nameof(InvoiceLine.InvoiceId), Name = "Lines", Aggregated = true)]
public sealed partial class Invoice
{
    public Guid Id { get; set; }

    [Required, StringLength(20)]
    [Unique]
    public string Number { get; set; } = "";

    [Reference<Customer>]
    public Guid CustomerId { get; set; }

    public DateOnly IssuedOn { get; set; }
}

/// <summary>A part of an <see cref="Invoice"/>: no navigation entry, edited inline; errors are keyed <c>Lines[2].Quantity</c>.</summary>
[Entity(DisplayMember = nameof(Description), NavigationGroup = null)]
public sealed partial class InvoiceLine
{
    public Guid Id { get; set; }

    [Reference<Invoice>(OnDelete = DeleteBehavior.Cascade)]
    public Guid InvoiceId { get; set; }

    [Required, StringLength(120)]
    public string Description { get; set; } = "";

    [Range(1, 1_000)]
    public int Quantity { get; set; } = 1;

    [Range(0, 100_000)]
    public decimal UnitPrice { get; set; }

    [Calculated(nameof(Quantity), nameof(UnitPrice), Caption = "Line total")]
    public decimal LineTotal => Quantity * UnitPrice;
}
#endregion
