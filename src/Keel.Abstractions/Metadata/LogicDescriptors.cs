using Keel.Data;
using Keel.Logic;
using Keel.Security;

namespace Keel.Metadata;

/// <summary>Compile-time description of a <see cref="CalculatedAttribute"/> member (non-persistent, computed in C#).</summary>
public sealed class CalculatedMemberDescriptor
{
    /// <summary>Stable id: <c>{Module}.{Entity}.{Member}</c>.</summary>
    public required string Id { get; init; }
    public required string Name { get; init; }
    /// <summary>Position in <see cref="EntityDescriptor.Calculated"/>; the ordinal used by <see cref="IKeelEntity{TSelf}.WriteCalculated"/>.</summary>
    public required int Index { get; init; }
    public required DataType DataType { get; init; }
    public required string Caption { get; init; }
    public bool IsNullable { get; init; }
    /// <summary>Persistent members the value depends on; the member is readable only when all of them are.</summary>
    public IReadOnlyList<string> DependsOn { get; init; } = [];
    public int Order { get; init; }
    public int? Scale { get; init; }
    public IReadOnlyList<EnumValue> EnumValues { get; init; } = [];
    public string? ClrType { get; init; }

    public override string ToString() => Id;
}

/// <summary>A tenant-scoped unique key (<see cref="UniqueAttribute"/>): index <c>(tenant_id, members...)</c>.</summary>
public sealed class UniqueKeyDescriptor
{
    /// <summary>The group name, or the member name for a single-member key.</summary>
    public required string Name { get; init; }
    /// <summary>Member names, in declaration order.</summary>
    public required IReadOnlyList<string> Members { get; init; }
    public string? Message { get; init; }
}

/// <summary>A <see cref="RuleCriteriaAttribute"/>: criteria JSON (wire format) the object must satisfy.</summary>
public sealed class RuleDescriptor
{
    /// <summary>Stable id: <c>{Module}.{Entity}.Rule{n}</c>.</summary>
    public required string Id { get; init; }
    public required string Criteria { get; init; }
    public required string Message { get; init; }
    public RuleContext Context { get; init; } = RuleContext.Save;
    public string? Member { get; init; }
}

public enum ActionKind : byte
{
    /// <summary>Runs directly (optionally after a confirmation).</summary>
    Simple,
    /// <summary>Asks for a parameters object first.</summary>
    Popup,
    /// <summary>Asks the caller to pick one of <see cref="ActionDescriptor.Choices"/>.</summary>
    SingleChoice,
}

public sealed record ActionChoice(string Value, string Caption);

/// <summary>
/// Compile-time description of a server action plus its compile-time dispatch (<see cref="Invoke"/>, a static lambda emitted by the
/// generator: no reflection). Stable id: <c>{Module}.{Entity}.{Method}</c>.
/// </summary>
public sealed class ActionDescriptor
{
    public required string Id { get; init; }
    /// <summary>The target entity; empty for app actions (<see cref="IsApp"/>).</summary>
    public required string EntityId { get; init; }
    /// <summary>An app action (<see cref="Logic.AppActions"/>, id <c>{Module}.App.{Method}</c>): no entity, no targets, deny by default.</summary>
    public bool IsApp => EntityId.Length == 0;
    /// <summary>
    /// Group id of an action expanded from an <see cref="Logic.InterfaceActions{T}"/> method: <c>{Module}.*.{Method}</c>, shared by every
    /// implementing entity's copy. <c>AllowAction</c> / <c>DenyAction</c> with the group id apply to all of them. Null otherwise.
    /// </summary>
    public string? Group { get; init; }
    /// <summary>Informational: the interface or [EntityBase] class an expanded action was declared for (full CLR name); null otherwise.</summary>
    public string? DeclaredFor { get; init; }
    public required string Name { get; init; }
    public required string Caption { get; init; }
    public Selection Selection { get; init; } = Selection.Single;
    public ActionKind Kind { get; init; }
    /// <summary>Criteria JSON every target must satisfy; null = no restriction.</summary>
    public string? TargetCriteria { get; init; }
    /// <summary>A pre-built target criteria (state machine transitions); wins over <see cref="TargetCriteria"/>.</summary>
    public Criteria.CriteriaNode? TargetCriteriaNode { get; init; }
    /// <summary>The state machine transition this action runs; null for ordinary actions.</summary>
    public TransitionDescriptor? Transition { get; init; }
    /// <summary>True when targets must satisfy <see cref="TargetCriteriaNode"/> or <see cref="TargetCriteria"/>.</summary>
    public bool HasTargetCriteria => TargetCriteriaNode is not null || TargetCriteria is not null;
    public string? Confirmation { get; init; }
    public string? Category { get; init; }
    public string? Icon { get; init; }
    /// <summary>Read or Write: the targets are loaded with this operation's predicate (and Read).</summary>
    public Operations RequiredOperation { get; init; } = Operations.Write;
    public int Order { get; init; }
    /// <summary>Popup actions: the parameters object (<see cref="EntityKind.Parameters"/>).</summary>
    public EntityDescriptor? Parameters { get; init; }
    /// <summary>Single-choice actions: the allowed values (enum names or explicit strings).</summary>
    public IReadOnlyList<ActionChoice> Choices { get; init; } = [];
    /// <summary>Single-choice actions with an enum parameter: the enum's CLR type name (informational).</summary>
    public string? ChoiceClrType { get; init; }
    /// <summary>Runs the action: the parameter is the parameters object (popup), the boxed enum value or string (single choice), or null.</summary>
    public required Func<ActionInvocation, object?, ValueTask> Invoke { get; init; }

    public override string ToString() => Id;
}
