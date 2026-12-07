using System.ComponentModel.DataAnnotations;
using Keel;

namespace DemoCenter.Module;

/// <summary>Customers exist in both tenants (Acme and Globex): the same screen shows disjoint rows per tenant.</summary>
[Entity(DisplayMember = nameof(Name), NavigationGroup = "Lists")]
public sealed partial class Customer
{
    public Guid Id { get; set; }

    [Required, StringLength(120)]
    public string Name { get; set; } = "";

    [StringLength(60)]
    public string? City { get; set; }

    #region demo:sensitive
    /// <summary>[Sensitive]: never exported, and the audit trail records "changed" without the values.</summary>
    [StringLength(20)]
    [Sensitive]
    public string? TaxNumber { get; set; }
    #endregion
}
