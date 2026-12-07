using Keel.Security;

namespace Keel;

/// <summary>
/// A non-persistent member computed in C# from other members (XAF PersistentAlias-lite):
/// <c>[Calculated(nameof(Price), nameof(Cost))] public decimal Margin => Price - Cost;</c>. The property must be get-only.
/// Calculated values are returned by get-by-id, <c>/new</c> and action results and shown read-only in detail views; they are not
/// stored, so they cannot be filtered, sorted, grouped or selected in list queries. A calculated member is readable only when every
/// <see cref="DependsOn"/> member is readable (otherwise it would leak the hidden value).
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class CalculatedAttribute(params string[] dependsOn) : Attribute
{
    /// <summary>Persistent members the value is computed from (drives read permission).</summary>
    public string[] DependsOn { get; } = dependsOn;
    public string? Caption { get; set; }
    /// <summary>Display order in default views. Default: after the persistent members, in declaration order.</summary>
    public int Order { get; set; } = int.MaxValue;
}

/// <summary>
/// The member's value must be unique within the tenant. Members with the same <see cref="Group"/> form one composite unique
/// key. Generates a unique index <c>(tenant_id, columns)</c> and a validation rule that runs before the write (friendly 400).
/// NULL values never conflict (PostgreSQL semantics).
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class UniqueAttribute : Attribute
{
    /// <summary>Name of a composite unique key shared by several members. Null: the member alone is unique.</summary>
    public string? Group { get; set; }
    /// <summary>Validation message. Default: "{Caption} must be unique."</summary>
    public string? Message { get; set; }
}

/// <summary>When a <see cref="RuleCriteriaAttribute"/> is evaluated.</summary>
public enum RuleContext : byte
{
    /// <summary>Before a new or changed object is written.</summary>
    Save,
    /// <summary>Before an object is deleted.</summary>
    Delete,
}

/// <summary>
/// An object-level validation rule: the object must satisfy <c>Criteria</c> (the criteria JSON wire format, e.g.
/// <c>{"field":"Price","op":"ge","value":0}</c>) in <see cref="Context"/>. The criteria is validated at compile time (syntax and member
/// names) and evaluated in memory with SQL semantics (UNKNOWN fails). Failures are reported under <see cref="Member"/> when set,
/// otherwise as an object-level error.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = true)]
public sealed class RuleCriteriaAttribute(string criteria) : Attribute
{
    public string Criteria { get; } = criteria;
    public string? Message { get; set; }
    public RuleContext Context { get; set; } = RuleContext.Save;
    /// <summary>Member the error is reported for (maps to a form field). Null: object-level error.</summary>
    public string? Member { get; set; }
}

/// <summary>How many objects an action runs on.</summary>
public enum Selection : byte
{
    /// <summary>No target objects (entity-level, e.g. "Import").</summary>
    None,
    Single,
    Multiple,
}

/// <summary>
/// Declares a server action on a method of an <c>EntityActions&lt;T&gt;</c> class. Signatures (checked at compile time):
/// <c>ValueTask M(ActionContext&lt;T&gt; ctx)</c> (simple), <c>ValueTask M(ActionContext&lt;T&gt; ctx, P parameters)</c> where P is a
/// <see cref="ParametersObjectAttribute"/> class (popup), or where P is an int-backed enum or a string with <see cref="Choices"/>
/// (single choice). <c>Task</c> is accepted instead of <c>ValueTask</c>. The stable action id is <c>{Module}.{Entity}.{Method}</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Method, Inherited = false)]
public sealed class ActionAttribute : Attribute
{
    public string? Caption { get; set; }
    public Selection Selection { get; set; } = Selection.Single;
    /// <summary>Criteria JSON every target must satisfy (checked on the server for every target; also drives <c>$actions</c>).</summary>
    public string? TargetCriteria { get; set; }
    /// <summary>Confirmation question shown before a simple action runs.</summary>
    public string? Confirmation { get; set; }
    public string? Category { get; set; }
    /// <summary>Icon name for the UI (the sample UI maps a few Tabler icon names).</summary>
    public string? Icon { get; set; }
    /// <summary>Operation the caller needs on the targets (and, by default, on the type to see the action). Read or Write.</summary>
    public Operations RequiredOperation { get; set; } = Operations.Write;
    public int Order { get; set; }
    /// <summary>Explicit choices of a single-choice action with a <c>string</c> parameter.</summary>
    public string[]? Choices { get; set; }
}

/// <summary>
/// Marks a <c>partial</c> class as the parameters of popup actions. The generator emits a non-persistent descriptor
/// (<c>EntityKind.Parameters</c>) and typed accessors; members support the same types and annotations as entity members
/// (<c>[Required]</c>, <c>[StringLength]</c>, <c>[Range]</c>, <c>[Member(Caption=...)]</c>), but no references, keys or storage options.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ParametersObjectAttribute : Attribute
{
    public string? Caption { get; set; }
}
