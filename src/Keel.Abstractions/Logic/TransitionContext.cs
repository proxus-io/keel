namespace Keel.Logic;

/// <summary>What <see cref="EntityStateMachine{T, TState}.OnTransition"/> receives: the transition, the states and the request's reason.</summary>
public sealed class TransitionContext<TState>(ActionInvocation invocation, TState from, TState to, string transition)
    : LogicContext(invocation.Session, invocation.Services, invocation.Aborted)
    where TState : struct, Enum
{
    public ActionInvocation Invocation { get; } = invocation;
    public TState From { get; } = from;
    public TState To { get; } = to;
    /// <summary>The transition name (e.g. <c>Order</c>).</summary>
    public string Transition { get; } = transition;
    /// <summary>The request's reason, or null.</summary>
    public string? Reason => Invocation.Reason;
    /// <summary>Fails the whole transition (every target) with 400 carrying <paramref name="message"/>; nothing is committed.</summary>
    public void Veto(string message) => Invocation.Veto(message);
}
