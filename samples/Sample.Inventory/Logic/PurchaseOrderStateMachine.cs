using Keel.Criteria;
using Keel.Logic;

namespace Sample.Inventory;

/// <summary>
/// Life cycle of a <see cref="PurchaseOrder"/>: Draft → Ordered → Received → Closed, with Cancel (reason required) and Reopen. Each transition
/// is an action <c>Inventory.PurchaseOrder.StateMachine.Status.{Transition}</c>; <see cref="PurchaseOrder.Status"/> itself cannot be written
/// directly by any role (it changes through these transitions only).
/// </summary>
public sealed class PurchaseOrderStateMachine : EntityStateMachine<PurchaseOrder, PurchaseOrderStatus>
{
    public override void Configure(StateMachineBuilder<PurchaseOrder, PurchaseOrderStatus> sm) => sm
        .Member(PurchaseOrder.Fields.Status, o => o.Status, (o, s) => o.Status = s)
        .Initial(PurchaseOrderStatus.Draft)
        .State(PurchaseOrderStatus.Draft, "gray")
        .State(PurchaseOrderStatus.Ordered, "blue")
        .State(PurchaseOrderStatus.Received, "teal")
        .State(PurchaseOrderStatus.Closed, "green", final: true)
        .State(PurchaseOrderStatus.Cancelled, "red", final: true)
        // An order without lines cannot be placed (collection count, evaluated in SQL).
        .Transition("Order", PurchaseOrderStatus.Draft, PurchaseOrderStatus.Ordered,
            t => t.When(Crit.Count(PurchaseOrder.Collections.Lines.Name, CompareOperator.Gt, 0)).Icon("player-play"))
        .Transition("Receive", PurchaseOrderStatus.Ordered, PurchaseOrderStatus.Received, t => t.Icon("check"))
        .Transition("Close", PurchaseOrderStatus.Received, PurchaseOrderStatus.Closed, t => t.Icon("lock"))
        .Transition("Cancel", [PurchaseOrderStatus.Draft, PurchaseOrderStatus.Ordered], PurchaseOrderStatus.Cancelled,
            t => t.RequireReason().Icon("ban").Confirmation("Cancel this order?"))
        .Transition("Reopen", PurchaseOrderStatus.Cancelled, PurchaseOrderStatus.Draft, t => t.Icon("arrow-back-up"));

    /// <summary>Placing the order stamps its order date.</summary>
    public override ValueTask OnTransition(PurchaseOrder order, TransitionContext<PurchaseOrderStatus> context)
    {
        if (context.Transition == "Order") order.OrderDate = DateOnly.FromDateTime(context.Now.UtcDateTime);
        return default;
    }
}
