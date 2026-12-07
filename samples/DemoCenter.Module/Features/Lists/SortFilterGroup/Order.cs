using System.ComponentModel.DataAnnotations;
using Keel;

namespace DemoCenter.Module;

public enum OrderStatus
{
    [Caption("New")] New = 0,
    [Caption("Paid")] Paid = 1,
    [Caption("Shipped")] Shipped = 2,
    [Caption("Cancelled")] Cancelled = 3,
}

public enum SalesRegion
{
    North = 0,
    South = 1,
    East = 2,
    West = 3,
}

#region demo:entity
/// <summary>2,000 orders in Acme: server-side sorting, typed filters, grouping with counts and keyset scrolling.</summary>
[Entity(DisplayMember = nameof(Number), NavigationGroup = "Lists")]
#region demo:appearance
// Conditional Appearance is UI only: the server still enforces permissions and validation.
[Appearance("Cancelled", Criteria = """{"field":"Status","op":"eq","value":"Cancelled"}""", Strikethrough = true, FontColor = "dimmed")]
[Appearance("BigOrder", Criteria = """{"field":"Total","op":"ge","value":4000}""", TargetItems = "Total", Bold = true, BackColor = "green.light")]
[Appearance("NewLocked", Criteria = """{"field":"Status","op":"ne","value":"New"}""", TargetItems = "CustomerId;Region",
    Enabled = false, Context = AppearanceContext.DetailView)]
#endregion
public sealed partial class Order
{
    public Guid Id { get; set; }

    [Required, StringLength(20)]
    [Unique(Message = "Another order already uses this number.")]
    public string Number { get; set; } = "";

    [Reference<Customer>]
    public Guid CustomerId { get; set; }

    #region demo:status-cell
    // The alias picks the colored badge cell the app registers (registerCell({ alias: 'orderStatus' }, ...)); the editor stays the default.
    [Member(EditorAlias = "orderStatus")]
    public OrderStatus Status { get; set; }
    #endregion

    public SalesRegion Region { get; set; }

    [Range(0, 1_000_000)]
    public decimal Total { get; set; }

    public DateOnly OrderedOn { get; set; }
}
#endregion
