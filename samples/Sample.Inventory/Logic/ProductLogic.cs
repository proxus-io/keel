using Keel.Logic;

namespace Sample.Inventory;

/// <summary>Business logic of <see cref="Product"/> (registered by the generator in the module manifest).</summary>
public sealed class ProductLogic : EntityLogic<Product>
{
    /// <summary>New products start as drafts owned by their creator (also the defaults of <c>GET /api/data/Inventory.Product/new</c>).</summary>
    public override void OnCreated(Product product, LogicContext context)
    {
        product.Status = ProductStatus.Draft;
        product.OwnerId = context.User.UserId;
    }

    /// <summary>Stamps every insert and every real change (a no-op save keeps the timestamp).</summary>
    public override ValueTask OnSaving(Product product, SaveContext context)
    {
        if (context.IsNew || context.ChangedMembers.Count > 0) product.UpdatedAt = context.Now;
        return default;
    }

    public override void Validate(Product product, ValidateContext context)
    {
        if (product.Status != ProductStatus.Discontinued && product.Price < product.Cost)
            context.Error(nameof(Product.Price), "The price must not be below the cost (unless the product is discontinued).");
    }
}

/// <summary>Stock movements keep <see cref="Product.Stock"/> up to date through the session (same transaction, row locked).</summary>
public sealed class StockMovementLogic : EntityLogic<StockMovement>
{
    public override void OnCreated(StockMovement movement, LogicContext context) => movement.MovedAt = context.Now;

    public override async ValueTask OnSaving(StockMovement movement, SaveContext context)
    {
        if (!context.IsNew) return;
        var product = await context.Session.GetAsync<Product>(movement.ProductId, forUpdate: true, context.Aborted);
        if (product is not null) product.Stock += movement.Quantity;
    }

    public override async ValueTask OnDeleting(StockMovement movement, DeleteContext context)
    {
        var product = await context.Session.GetAsync<Product>(movement.ProductId, forUpdate: true, context.Aborted);
        if (product is null) context.Veto("The product of this movement is not available.");
        else product.Stock -= movement.Quantity;
    }

    public override void Validate(StockMovement movement, ValidateContext context)
    {
        if (!context.IsNew && (context.Changed(nameof(StockMovement.Quantity)) || context.Changed(nameof(StockMovement.ProductId))))
            context.Error("A booked stock movement cannot be changed: delete it and book a new one.");
    }
}
