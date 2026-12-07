using System.ComponentModel.DataAnnotations;
using Keel;

namespace Sample.Inventory;

/// <summary>Free labels of products (many-to-many: <see cref="Product"/>.Tags).</summary>
[Entity(DisplayMember = nameof(Name))]
public sealed partial class Tag
{
    public Guid Id { get; set; }

    [StringLength(60)]
    [Unique(Message = "A tag with this name already exists.")]
    public string Name { get; set; } = "";

    [StringLength(20)]
    public string? Color { get; set; }
}
