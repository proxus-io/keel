using Keel.Logic;

namespace DemoCenter.Module;

#region demo:logic
/// <summary>Runs for every imported row exactly as for a form save: the preview reports the error on the Price cell.</summary>
public sealed class ProductLogic : EntityLogic<Product>
{
    public override ValueTask OnSaving(Product product, SaveContext context)
    {
        product.UpdatedAt = context.Now;
        return ValueTask.CompletedTask;
    }

    public override void Validate(Product product, ValidateContext context)
    {
        if (product.Price < product.Cost) context.Error(nameof(Product.Price), "Price is below cost.");
    }
}
#endregion
