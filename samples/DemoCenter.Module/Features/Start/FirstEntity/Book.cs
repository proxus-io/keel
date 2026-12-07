using System.ComponentModel.DataAnnotations;
using Keel;

namespace DemoCenter.Module;

#region demo:entity
/// <summary>A plain entity: build, migrate, and the list, form, filters and lookups exist without UI code.</summary>
[Entity(DisplayMember = nameof(Title), NavigationGroup = "Start")]
public sealed partial class Book
{
    public Guid Id { get; set; }

    [Required, StringLength(200)]
    public string Title { get; set; } = "";

    [StringLength(17)]
    public string? Isbn { get; set; }

    public DateOnly? PublishedOn { get; set; }

    [Range(0, 10_000)]
    public decimal Price { get; set; }

    [Range(1, 5_000)]
    public int Pages { get; set; } = 100;

    public bool InStock { get; set; }

    #region demo:author
    /// <summary>Lookup editor, reference column (shows the author's DisplayMember) and filter by author.</summary>
    [Reference<Author>]
    public Guid? AuthorId { get; set; }
    #endregion

    #region demo:rating
    /// <summary>A custom editor through an alias: the web app registers <c>registerEditor({ alias: 'rating' }, RatingEditor)</c>.</summary>
    [Range(0, 5)]
    [Member(EditorAlias = "rating")]
    public int Rating { get; set; }
    #endregion
}
#endregion
