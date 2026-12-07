using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Keel;
using Keel.Logic;

namespace Sample.Inventory;

/// <summary>Parameters of <see cref="ProductActions.AdjustPrice"/> (popup form generated from this class).</summary>
[ParametersObject(Caption = "Adjust price")]
public sealed partial class PriceAdjustment
{
    /// <summary>Percentage to add (negative lowers the price).</summary>
    [Range(-90, 500)]
    [Member(Caption = "Change (%)")]
    public decimal Percent { get; set; } = 10;

    [StringLength(200)]
    public string? Reason { get; set; }
}

/// <summary>Server actions of <see cref="Product"/>. Ids: <c>Inventory.Product.{Method}</c>.</summary>
public sealed class ProductActions : EntityActions<Product>
{
    [Action(Caption = "Activate", Selection = Selection.Multiple, Icon = "player-play", Order = 1,
        TargetCriteria = """{"field":"Status","op":"eq","value":"Draft"}""")]
    public ValueTask Activate(ActionContext<Product> context)
    {
        foreach (var product in context.Targets) product.Status = ProductStatus.Active;
        context.Message = context.Targets.Count == 1 ? "1 product activated." : $"{context.Targets.Count} products activated.";
        return default;
    }

    [Action(Caption = "Discontinue", Selection = Selection.Single, Icon = "ban", Order = 2,
        Confirmation = "Discontinue this product? It can no longer be sold.",
        TargetCriteria = """{"field":"Status","op":"ne","value":"Discontinued"}""")]
    public ValueTask Discontinue(ActionContext<Product> context)
    {
        context.Target.Status = ProductStatus.Discontinued;
        context.Message = $"'{context.Target.Name}' discontinued.";
        return default;
    }

    [Action(Caption = "Adjust price", Selection = Selection.Multiple, Icon = "percentage", Order = 3, Category = "Pricing")]
    public ValueTask AdjustPrice(ActionContext<Product> context, PriceAdjustment parameters)
    {
        foreach (var product in context.Targets)
            product.Price = decimal.Round(product.Price * (1 + parameters.Percent / 100m), 2, MidpointRounding.AwayFromZero);
        context.Message = string.Create(CultureInfo.InvariantCulture, $"Prices of {context.Targets.Count} product(s) changed by {parameters.Percent:0.##} %.");
        return default;
    }

    [Action(Caption = "Set status", Selection = Selection.Multiple, Icon = "flag", Order = 4)]
    public ValueTask SetStatus(ActionContext<Product> context, ProductStatus status)
    {
        foreach (var product in context.Targets) product.Status = status;
        context.Message = $"Status set to {status} on {context.Targets.Count} product(s).";
        return default;
    }
}
