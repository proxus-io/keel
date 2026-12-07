using System.ComponentModel.DataAnnotations;
using Keel;

namespace DemoCenter.Module;

/// <summary>Import target for references: a "Kategori" column holding names resolves to these rows (only the ones the caller can read).</summary>
[Entity(DisplayMember = nameof(Name), NavigationGroup = "Integration")]
[ImportKey(nameof(Code))]
public sealed partial class ProductCategory
{
    public Guid Id { get; set; }

    [Required, StringLength(20), Unique]
    public string Code { get; set; } = "";

    [Required, StringLength(80), Unique]
    public string Name { get; set; } = "";

    /// <summary>Hidden from the Clerk role by an object criterion: the import cannot resolve it for a clerk either.</summary>
    public bool Internal { get; set; }
}
