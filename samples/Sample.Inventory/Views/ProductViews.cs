using Keel.Views;

namespace Sample.Inventory;

/// <summary>
/// The Product views in C# (module layer): a tabbed detail form, a named "Quick" form (<c>?view=Inventory.Product.Quick.DetailView</c>)
/// and list defaults (Stock width, UpdatedAt initially hidden, sorted by name). Members not placed explicitly follow through the
/// implicit <c>Rest()</c> of default views. Placing Cost here does not reveal it: the trimmer removes it for roles that cannot read it.
/// </summary>
public sealed class ProductViews : EntityViews<Product>
{
    public override void Configure(ViewsBuilder v)
    {
        v.Detail(d => d.Columns(2)
            .Group("Identity", g => g.Columns(2).Items(Product.Fields.Name, Product.Fields.Sku, Product.Fields.CategoryId, Product.Fields.Status,
                Product.Fields.PhotoId))
            .Tabs("Main", t => t
                .Tab("Pricing", p => p.Columns(3).Items(Product.Fields.Price, Product.Fields.Cost).Item(nameof(Product.Margin)))
                .Tab("Stock", s => s.Item(Product.Fields.Stock).Collection("Movements"))
                .Tab("Tags", s => s.Collection("Tags")))
            .Rest());
        v.Detail("Quick", d => d.Caption("Quick edit").Items(Product.Fields.Name, Product.Fields.Price, Product.Fields.Status));
        // Same column order as the default list (existing bookmarks and tests keep working), with view defaults on top; the photo
        // thumbnail leads.
        v.List(l => l
            .Column(Product.Fields.PhotoId, width: 64)
            .Columns(Product.Fields.Name, Product.Fields.Sku, Product.Fields.Price, Product.Fields.Cost)
            .Column(Product.Fields.Stock, width: 90)
            .Columns(Product.Fields.Status, Product.Fields.CategoryId, Product.Fields.OwnerId, Product.Fields.ReleasedOn, Product.Fields.Attributes)
            .Column(Product.Fields.UpdatedAt, visible: false)
            .SortBy(Product.Fields.Name));
    }
}
