using System.ComponentModel.DataAnnotations;
using Keel;

namespace Sample.Inventory;

[Entity(DisplayMember = nameof(Name), NavigationGroup = "Sales")]
public sealed partial class Customer
{
    public Guid Id { get; set; }

    [StringLength(200)]
    public string Name { get; set; } = "";

    [StringLength(254)]
    public string Email { get; set; } = "";

    [StringLength(100)]
    public string? Country { get; set; }

    public decimal? CreditLimit { get; set; }
}
