using System.ComponentModel.DataAnnotations;
using Keel;
using Keel.Logic;

namespace DemoCenter.Module;

public enum QuoteStatus
{
    Draft = 0,
    Sent = 1,
    Accepted = 2,
    Declined = 3,
}

#region demo:entity
/// <summary>Document numbers assigned by the server: per tenant, gapless, restarting every year. Clients cannot set them.</summary>
[Entity(DisplayMember = nameof(Number), NavigationGroup = "Logic")]
public sealed partial class Quote
{
    public Guid Id { get; set; }

    /// <summary>Q-2026-0001, Q-2026-0002, … assigned when the quote is created (the counter restarts every year).</summary>
    [StringLength(20)]
    [AutoNumber("Q-{yyyy}-{0000}")]
    [Unique]
    public string Number { get; set; } = "";

    [Required, StringLength(120)]
    public string Title { get; set; } = "";

    [Range(0, 1_000_000)]
    public decimal Amount { get; set; }

    public QuoteStatus Status { get; set; }

    /// <summary>SO-2612-001: assigned only when the quote is accepted (transition Accept); empty until then.</summary>
    [StringLength(20)]
    [AutoNumber("SO-{yy}{MM}-{000}", When = AutoNumberWhen.OnTransition, Transition = "Accept")]
    [Unique]
    public string? OrderNumber { get; set; }
}
#endregion

#region demo:machine
/// <summary>Draft → Sent → Accepted / Declined. Accept also numbers the sales order (<see cref="Quote.OrderNumber"/>).</summary>
public sealed class QuoteStateMachine : EntityStateMachine<Quote, QuoteStatus>
{
    public override void Configure(StateMachineBuilder<Quote, QuoteStatus> sm) => sm
        .Member(Quote.Fields.Status, q => q.Status, (q, s) => q.Status = s)
        .Initial(QuoteStatus.Draft)
        .State(QuoteStatus.Draft, "gray")
        .State(QuoteStatus.Sent, "blue")
        .State(QuoteStatus.Accepted, "green", final: true)
        .State(QuoteStatus.Declined, "red", final: true)
        .Transition("Send", QuoteStatus.Draft, QuoteStatus.Sent, t => t.Icon("send"))
        .Transition("Accept", QuoteStatus.Sent, QuoteStatus.Accepted, t => t.Icon("check"))
        .Transition("Decline", QuoteStatus.Sent, QuoteStatus.Declined, t => t.Icon("x"));
}
#endregion
