using Keel.Criteria;
using Keel.Data;

namespace Keel.Logic;

/// <summary>Who may set a state member directly (PATCH / POST / action code), besides its transitions and trusted server logic.</summary>
public enum StateDirectEdit : byte
{
    /// <summary>Nobody (default): the state changes through transitions only, unless a role has <c>AllowSetState</c>.</summary>
    Never,
    /// <summary>Administrative roles may also set the state member directly (still subject to <c>DenySetState</c>).</summary>
    Administrators,
}

/// <summary>Ids of state machines and their transitions (transition ids are action ids).</summary>
public static class StateMachineIds
{
    /// <summary><c>{EntityId}.StateMachine.{Name}</c>.</summary>
    public static string Machine(string entityId, string name) => entityId + ".StateMachine." + name;
    /// <summary><c>{EntityId}.StateMachine.{Machine}.{Transition}</c>: the action id of the transition.</summary>
    public static string Transition(string entityId, string machine, string transition) => Machine(entityId, machine) + "." + transition;
}

/// <summary>Declares a state machine (<see cref="EntityStateMachine{T, TState}.Configure"/>). Problems are reported together at startup.</summary>
public sealed class StateMachineBuilder<T, TState> where T : class, IKeelEntity<T> where TState : struct, Enum
{
    internal string? MemberName;
    internal Func<T, TState>? Getter;
    internal Action<T, TState>? Setter;
    internal TState? InitialState;
    internal StateDirectEdit DirectEditMode;
    internal readonly List<(TState State, string? Color, bool Final)> States = [];
    internal readonly List<(string Name, TState[] From, TState To, TransitionBuilder Options)> Transitions = [];

    /// <summary>The state member: its name (use the generated <c>Fields</c> constant) and a typed getter / setter (no reflection).</summary>
    public StateMachineBuilder<T, TState> Member(string member, Func<T, TState> get, Action<T, TState> set)
    {
        MemberName = member;
        Getter = get;
        Setter = set;
        return this;
    }

    /// <summary>The state of new objects (default: the first enum value). Set before OnCreated, which may still change it.</summary>
    public StateMachineBuilder<T, TState> Initial(TState state)
    {
        InitialState = state;
        return this;
    }

    /// <summary>Presentation of a state: a UI color name (e.g. <c>gray</c>, <c>blue</c>, <c>green</c>) and whether it is final.</summary>
    public StateMachineBuilder<T, TState> State(TState state, string? color = null, bool final = false)
    {
        States.Add((state, color, final));
        return this;
    }

    /// <summary>A transition named <paramref name="name"/> (<c>[A-Za-z][A-Za-z0-9]*</c>) from <paramref name="from"/> to <paramref name="to"/>.</summary>
    public StateMachineBuilder<T, TState> Transition(string name, TState from, TState to, Action<TransitionBuilder>? configure = null) =>
        Transition(name, [from], to, configure);

    /// <summary>A transition from any of <paramref name="from"/> to <paramref name="to"/>.</summary>
    public StateMachineBuilder<T, TState> Transition(string name, TState[] from, TState to, Action<TransitionBuilder>? configure = null)
    {
        var options = new TransitionBuilder();
        configure?.Invoke(options);
        Transitions.Add((name, from ?? [], to, options));
        return this;
    }

    /// <summary>Whether administrative roles may set the state member directly (default <see cref="StateDirectEdit.Never"/>).</summary>
    public StateMachineBuilder<T, TState> DirectEdit(StateDirectEdit mode)
    {
        DirectEditMode = mode;
        return this;
    }
}

/// <summary>Options of one transition.</summary>
public sealed class TransitionBuilder
{
    internal CriteriaNode? GuardNode;
    internal bool Reason;
    internal string? CaptionText, IconName, ConfirmationText;
    internal int? OrderValue;

    /// <summary>Precondition every target must satisfy (criteria of the entity, evaluated in SQL; collection criteria allowed).</summary>
    public TransitionBuilder When(CriteriaNode guard)
    {
        GuardNode = GuardNode is null ? guard : Crit.And(GuardNode, guard);
        return this;
    }

    /// <summary>The request must carry a non-empty reason (recorded in the audit log).</summary>
    public TransitionBuilder RequireReason(bool required = true)
    {
        Reason = required;
        return this;
    }

    public TransitionBuilder Caption(string caption)
    {
        CaptionText = caption;
        return this;
    }

    public TransitionBuilder Icon(string icon)
    {
        IconName = icon;
        return this;
    }

    /// <summary>A question the UI asks before running the transition.</summary>
    public TransitionBuilder Confirmation(string text)
    {
        ConfirmationText = text;
        return this;
    }

    public TransitionBuilder Order(int order)
    {
        OrderValue = order;
        return this;
    }
}
