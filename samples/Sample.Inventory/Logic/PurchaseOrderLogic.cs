using Keel.Logic;

namespace Sample.Inventory;

/// <summary>Defaults of a new purchase order (its initial status comes from <see cref="PurchaseOrderStateMachine"/>).</summary>
public sealed class PurchaseOrderLogic : EntityLogic<PurchaseOrder>
{
    /// <remarks>The number is not set here: <see cref="PurchaseOrder.Number"/> is [AutoNumber] and assigned in the commit.</remarks>
    public override void OnCreated(PurchaseOrder order, LogicContext context) =>
        order.OrderDate = DateOnly.FromDateTime(context.Now.UtcDateTime);
}

/// <summary>
/// Keeps <see cref="PurchaseOrder.OrderTotal"/> equal to the sum of the line totals. Runs for every new, changed or deleted line in the
/// same transaction; <c>LoadCollectionAsync</c> returns the lines as this unit of work sees them (pending new lines included, deleted
/// ones excluded), so a save with several line changes ends with the right total.
/// </summary>
public sealed class PurchaseOrderLineLogic : EntityLogic<PurchaseOrderLine>
{
    public override ValueTask OnSaving(PurchaseOrderLine line, SaveContext context) => RecomputeAsync(line, context);

    public override ValueTask OnDeleting(PurchaseOrderLine line, DeleteContext context) => RecomputeAsync(line, context);

    private static async ValueTask RecomputeAsync(PurchaseOrderLine line, LogicContext context)
    {
        var order = await context.Session.GetAsync<PurchaseOrder>(line.OrderId, forUpdate: true, context.Aborted);
        if (order is null) return; // the order is being deleted (or is not readable): nothing to maintain
        var lines = await context.Session.LoadCollectionAsync(order, PurchaseOrder.Collections.Lines, cancellationToken: context.Aborted);
        order.OrderTotal = lines.Sum(l => l.Quantity * l.UnitPrice);
    }
}
