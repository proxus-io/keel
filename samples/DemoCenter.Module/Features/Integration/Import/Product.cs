using System.ComponentModel.DataAnnotations;
using Keel;

namespace DemoCenter.Module;

public enum ProductStatus
{
    Draft = 0,
    [Semantic("schema:InStock")]
    Active = 1,
    [Semantic("schema:Discontinued")]
    Discontinued = 2,
}

#region demo:product
/// <summary>
/// [ImportKey]: an import row whose Code matches an existing product updates it, otherwise it creates one. Every row runs the same
/// validation as a form save (annotations, [Unique], [RuleCriteria], ProductLogic.Validate) in the preview and again on commit.
/// </summary>
[Entity(DisplayMember = nameof(Name), NavigationGroup = "Integration")]
[Semantic("schema:Product")]
[Audited]
[ImportKey(nameof(Code))]
[RuleCriteria("""{"field":"Price","op":"ge","value":0}""", Message = "Price cannot be negative.", Member = nameof(Price))]
public sealed partial class Product
{
    public Guid Id { get; set; }

    // ECLASS IRDIs of the IDTA Digital Nameplate: product article number / product designation of the manufacturer.
    [Required, StringLength(20), Unique]
    [Semantic("schema:sku", Also = ["0173-1#02-AAO676#003"])]
    public string Code { get; set; } = "";

    [Required, StringLength(120)]
    [Semantic("schema:name", Also = ["0173-1#02-AAW338#001"])]
    public string Name { get; set; } = "";

    [Reference<ProductCategory>]
    public Guid? CategoryId { get; set; }

    [Range(0, 1_000_000)]
    [Semantic("schema:price")]
    public decimal Price { get; set; }

    [Range(0, 1_000_000)]
    public decimal Cost { get; set; }

    public int Stock { get; set; }

    public ProductStatus Status { get; set; }

    public DateOnly? ReleasedOn { get; set; }

    public bool Active { get; set; } = true;

    /// <summary>Set by ProductLogic; read-only members are never offered in the column mapping.</summary>
    [Member(ReadOnly = true)]
    public DateTimeOffset? UpdatedAt { get; set; }

    /// <summary>Files are uploaded through the form, never imported.</summary>
    [File(Image = true, MaxBytes = 1_000_000)]
    public Guid? PhotoId { get; set; }
}
#endregion
