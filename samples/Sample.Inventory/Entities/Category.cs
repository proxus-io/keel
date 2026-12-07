using System.ComponentModel.DataAnnotations;
using Keel;

namespace Sample.Inventory;

[Entity(DisplayMember = nameof(Name))]
[Collection<Product>(nameof(Product.CategoryId), Name = "Products")]
public sealed partial class Category
{
    public Guid Id { get; set; }

    [StringLength(100)]
    public string Name { get; set; } = "";

    [StringLength(20)]
    public string? Code { get; set; }

    public string? Description { get; set; }
}
