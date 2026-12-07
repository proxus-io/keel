using Keel.Views;

namespace DemoCenter.Module;

#region demo:views
/// <summary>A named detail view ("Showcase"): the web app overrides it by file name (overrides/Demo.Book.Showcase.DetailView.tsx),
/// while the default Book views stay untouched.</summary>
public sealed class BookViews : EntityViews<Book>
{
    public override void Configure(ViewsBuilder v) =>
        v.Detail("Showcase", d => d.Caption("Book showcase").Columns(2)
            .Items(Book.Fields.Title, Book.Fields.AuthorId, Book.Fields.Rating, Book.Fields.Price)
            .Rest());
}
#endregion
