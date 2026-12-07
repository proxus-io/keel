using System.ComponentModel.DataAnnotations;
using Keel;

namespace DemoCenter.Module;

#region demo:entity
/// <summary>Referenced by <see cref="Book.AuthorId"/>. DisplayMember is what lookups and reference columns show.</summary>
[Entity(DisplayMember = nameof(Name), NavigationGroup = "Model")]
[Collection<Book>(nameof(Book.AuthorId), Name = "Books")]
public sealed partial class Author
{
    public Guid Id { get; set; }

    [Required, StringLength(120)]
    public string Name { get; set; } = "";

    [StringLength(60)]
    public string? Country { get; set; }
}
#endregion
