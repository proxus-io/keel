using Keel.Criteria;
using Keel.Logic;

namespace Keel.Metadata;

/// <summary>
/// A state machine over an enum member of an entity (<see cref="EntityStateMachine{T, TState}"/>), built once at startup. Every
/// transition is also an ordinary <see cref="ActionDescriptor"/> (<see cref="Actions"/>), so action permissions, meta, <c>$actions</c>
/// and translations apply unchanged. Stable id: <c>{Entity}.StateMachine.{Name}</c>.
/// </summary>
public sealed class StateMachineDescriptor
{
    public required string Id { get; init; }
    public required string EntityId { get; init; }
    public required string Name { get; init; }
    /// <summary>The state member (a non-nullable enum member).</summary>
    public required string Member { get; init; }
    public required int MemberIndex { get; init; }
    /// <summary>The state of a new object (set before OnCreated).</summary>
    public required long Initial { get; init; }
    /// <summary>Every value of the enum, in enum order.</summary>
    public required IReadOnlyList<StateDescriptor> States { get; init; }
    public required IReadOnlyList<TransitionDescriptor> Transitions { get; init; }
    /// <summary>Who may set the state member directly (besides its transitions and trusted server logic).</summary>
    public StateDirectEdit DirectEdit { get; init; }
    /// <summary>One action per transition, in declaration order.</summary>
    public required IReadOnlyList<ActionDescriptor> Actions { get; init; }

    public StateDescriptor? FindState(long value)
    {
        foreach (var s in States)
            if (s.Value == value) return s;
        return null;
    }

    public override string ToString() => Id;
}

/// <summary>One state: an enum value with an optional UI color and whether it is final (no transition leaves it by design).</summary>
public sealed record StateDescriptor(string Name, long Value, string? Color, bool Final);

/// <summary>One transition: from any of <see cref="From"/> to <see cref="To"/>, when <see cref="Guard"/> holds (evaluated in SQL).</summary>
public sealed class TransitionDescriptor
{
    /// <summary>The action id: <c>{Machine.Id}.{Name}</c>.</summary>
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required IReadOnlyList<long> From { get; init; }
    public required long To { get; init; }
    /// <summary>Precondition of every target (criteria of the entity; collection criteria allowed). Never published.</summary>
    public CriteriaNode? Guard { get; init; }
    /// <summary>The request must carry a non-empty <c>reason</c> (recorded in the audit log).</summary>
    public bool RequireReason { get; init; }
    public StateMachineDescriptor Machine { get; internal set; } = null!;

    public override string ToString() => Id;
}
