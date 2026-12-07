using System.Globalization;
using Keel.Criteria;
using Keel.Data;
using Keel.Metadata;
using Keel.Security;

namespace Keel.Logic;

/// <summary>Untyped view of an <see cref="EntityStateMachine{T, TState}"/> (instances are created by the generated module manifest).</summary>
public interface IEntityStateMachine
{
    string EntityId { get; }
    /// <summary>Runs Configure, validates the declaration against <paramref name="entity"/> and builds the descriptor (with its actions).</summary>
    StateMachineDescriptor Build(EntityDescriptor entity);
}

/// <summary>
/// A state machine over an enum member of <typeparamref name="T"/>. Derive a <c>sealed</c> class with a parameterless constructor in the
/// entity's module; the generator registers it in the module manifest:
/// <code>
/// public sealed class OrderStateMachine : EntityStateMachine&lt;Order, OrderStatus&gt;
/// {
///     public override void Configure(StateMachineBuilder&lt;Order, OrderStatus&gt; sm) =&gt; sm
///         .Member(Order.Fields.Status, o =&gt; o.Status, (o, s) =&gt; o.Status = s)
///         .Transition("Submit", OrderStatus.Draft, OrderStatus.Submitted, t =&gt; t.When(Crit.Count("Lines", CompareOperator.Gt, 0)))
///         .Transition("Cancel", [OrderStatus.Draft, OrderStatus.Submitted], OrderStatus.Cancelled, t =&gt; t.RequireReason());
/// }
/// </code>
/// Every transition becomes a bulk action <c>{Entity}.StateMachine.{Name}.{Transition}</c> (Write; permissions via
/// <c>AllowAction</c>/<c>DenyAction</c>). The state member itself is owned by the machine: no role may write it directly unless it has
/// <c>AllowSetState</c>, or the machine allows <see cref="StateDirectEdit.Administrators"/>. Entity logic (OnCreated / OnSaving) stays trusted.
/// Guards (<see cref="TransitionBuilder.When"/>) are evaluated in SQL in system mode, like action target criteria.
/// </summary>
public abstract class EntityStateMachine<T, TState> : IEntityStateMachine where T : class, IKeelEntity<T> where TState : struct, Enum
{
    public string EntityId => T.Descriptor.Id;

    /// <summary>Id segment of the machine; null (default) uses the state member name.</summary>
    public virtual string? Name => null;

    public abstract void Configure(StateMachineBuilder<T, TState> machine);

    /// <summary>
    /// Runs per target after the state member was set, inside the action's session (before commit). Changes it makes are permission-checked
    /// like action code; moving the state anywhere but <see cref="TransitionContext{TState}.To"/> is rejected (403).
    /// <see cref="TransitionContext{TState}.Veto"/> fails the whole transition with 400.
    /// </summary>
    public virtual ValueTask OnTransition(T obj, TransitionContext<TState> context) => default;

    private static long Value(TState state) => Convert.ToInt64(state, CultureInfo.InvariantCulture);

    StateMachineDescriptor IEntityStateMachine.Build(EntityDescriptor entity)
    {
        var b = new StateMachineBuilder<T, TState>();
        Configure(b);
        var owner = GetType().Name;
        var errors = new List<string>();
        MemberDescriptor? member = null;
        if (b.MemberName is null || b.Getter is null || b.Setter is null) errors.Add("Member(...) is required");
        else if (entity.FindMember(b.MemberName) is not { } m) errors.Add($"unknown member '{b.MemberName}'");
        else if (m.DataType != DataType.Enum || m.IsNullable) errors.Add($"member '{m.Name}' is not a non-nullable enum");
        else member = m;

        string? NameOf(long v) => member?.EnumValues.FirstOrDefault(e => e.Value == v)?.Name;
        void CheckValue(TState s, string where)
        {
            if (member is not null && NameOf(Value(s)) is null) errors.Add($"{where}: '{s}' is not a value of '{member.Name}'");
        }

        foreach (var (state, _, _) in b.States) CheckValue(state, "State");
        if (b.States.GroupBy(s => Value(s.State)).FirstOrDefault(g => g.Count() > 1) is { } dupState)
            errors.Add($"state '{dupState.First().State}' is declared twice");
        if (b.InitialState is { } initialState) CheckValue(initialState, "Initial");

        var machineName = Name ?? member?.Name ?? b.MemberName ?? "State";
        if (!IsIdentifier(machineName)) errors.Add($"machine name '{machineName}' must match [A-Za-z][A-Za-z0-9]*");
        var machineId = StateMachineIds.Machine(entity.Id, machineName);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, from, to, _) in b.Transitions)
        {
            if (!IsIdentifier(name)) errors.Add($"transition name '{name}' must match [A-Za-z][A-Za-z0-9]*");
            else if (!seen.Add(name)) errors.Add($"transition '{name}' is declared twice");
            if (from.Length == 0) errors.Add($"transition '{name}' has no source state");
            foreach (var f in from) CheckValue(f, $"transition '{name}'");
            CheckValue(to, $"transition '{name}'");
            if (from.Any(f => Value(f) == Value(to))) errors.Add($"transition '{name}' leads from '{to}' to itself");
        }
        if (errors.Count > 0 || member is null)
            throw new InvalidOperationException($"State machine '{owner}' of '{entity.Id}' is invalid: {string.Join("; ", errors)}.");

        var states = member.EnumValues.Select(v =>
        {
            var declared = b.States.FirstOrDefault(s => Value(s.State) == v.Value);
            return new StateDescriptor(v.Name, v.Value, declared.Color, declared.Final);
        }).ToList();
        var transitions = new List<TransitionDescriptor>();
        var actions = new List<ActionDescriptor>();
        var get = b.Getter!;
        var set = b.Setter!;
        var stateMember = member.Name;
        for (var i = 0; i < b.Transitions.Count; i++)
        {
            var (name, from, to, options) = b.Transitions[i];
            var id = StateMachineIds.Transition(entity.Id, machineName, name);
            var fromValues = from.Select(Value).Distinct().ToList();
            var transition = new TransitionDescriptor
            {
                Id = id, Name = name, From = fromValues, To = Value(to), Guard = options.GuardNode, RequireReason = options.Reason,
            };
            var inState = Crit.In(stateMember, [.. fromValues.Select(v => Operand.Of(v))]);
            transitions.Add(transition);
            actions.Add(new ActionDescriptor
            {
                Id = id,
                EntityId = entity.Id,
                Name = name,
                Caption = options.CaptionText ?? ToWords(name),
                Selection = Selection.Multiple,
                Kind = ActionKind.Simple,
                RequiredOperation = Operations.Write,
                TargetCriteriaNode = options.GuardNode is null ? inState : Crit.And(inState, options.GuardNode),
                Confirmation = options.ConfirmationText,
                Icon = options.IconName,
                Order = options.OrderValue ?? i,
                Transition = transition,
                Invoke = async (invocation, _) =>
                {
                    foreach (var target in invocation.Targets)
                    {
                        var obj = target as T ?? throw new InvalidOperationException($"Target of '{id}' is not a {entity.Name}.");
                        var previous = get(obj);
                        set(obj, to);
                        await OnTransition(obj, new TransitionContext<TState>(invocation, previous, to, name));
                    }
                },
            });
        }
        var descriptor = new StateMachineDescriptor
        {
            Id = machineId,
            EntityId = entity.Id,
            Name = machineName,
            Member = member.Name,
            MemberIndex = member.Index,
            Initial = b.InitialState is { } initial ? Value(initial) : member.EnumValues.Count > 0 ? member.EnumValues[0].Value : 0,
            States = states,
            Transitions = transitions,
            DirectEdit = b.DirectEditMode,
            Actions = actions,
        };
        foreach (var t in transitions) t.Machine = descriptor;
        return descriptor;
    }

    private static bool IsIdentifier(string? name)
    {
        if (string.IsNullOrEmpty(name) || !char.IsAsciiLetter(name[0])) return false;
        foreach (var c in name)
            if (!char.IsAsciiLetterOrDigit(c)) return false;
        return true;
    }

    /// <summary><c>PutOnHold</c> → <c>Put On Hold</c> (same convention as generated captions).</summary>
    internal static string ToWords(string name)
    {
        var sb = new System.Text.StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (i > 0 && char.IsUpper(c)
                && (char.IsLower(name[i - 1]) || char.IsDigit(name[i - 1]) || (i + 1 < name.Length && char.IsLower(name[i + 1]))))
                sb.Append(' ');
            sb.Append(c);
        }
        return sb.ToString();
    }
}
