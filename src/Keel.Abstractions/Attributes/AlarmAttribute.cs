namespace Keel;

/// <summary>How urgent an alarm is (UI colors, toasts for <see cref="Critical"/>, sort order).</summary>
public enum AlarmSeverity : byte
{
    Info,
    Warning,
    Critical,
}

/// <summary>What an <see cref="AlarmAttribute"/> watches.</summary>
public enum AlarmCondition : byte
{
    /// <summary>Telemetry: the bucket aggregate of <see cref="AlarmAttribute.Member"/> is above <see cref="AlarmAttribute.High"/>.</summary>
    Above,
    /// <summary>Telemetry: the bucket aggregate is below <see cref="AlarmAttribute.Low"/>.</summary>
    Below,
    /// <summary>Telemetry: the bucket aggregate is below <see cref="AlarmAttribute.Low"/> or above <see cref="AlarmAttribute.High"/>.</summary>
    OutsideRange,
    /// <summary>Telemetry: the change of the bucket aggregate per minute exceeds <see cref="AlarmAttribute.High"/> in either direction.</summary>
    RateOfChange,
    /// <summary>Telemetry: a scope object sent nothing for <see cref="AlarmAttribute.StaleSeconds"/> (stale data).</summary>
    NoData,
    /// <summary>Entities: the object matches <see cref="AlarmAttribute.Criteria"/> (e.g. "order overdue").</summary>
    Criteria,
}

/// <summary>The clock a <see cref="AlarmCondition.NoData"/> rule measures silence against.</summary>
public enum AlarmStaleReference : byte
{
    /// <summary>Wall-clock time: a feed that stops entirely makes every scope object stale.</summary>
    WallClock,
    /// <summary>The newest reading of any scope object of the tenant: only objects that fall silent while others keep reporting are
    /// stale (a stopped collector raises nothing).</summary>
    Fleet,
}

/// <summary>
/// Declares an alarm rule (repeatable), evaluated on the server by the alarm engine (<c>Keel:Alarms</c>). Validated by the generator
/// (KEEL045). Two kinds:
/// <list type="bullet">
/// <item><b>Telemetry</b> (on a <see cref="TelemetryAttribute"/> class): a threshold, range, rate-of-change or no-data rule on a numeric
/// <see cref="Member"/>, evaluated per <see cref="Scope"/> object (a Guid member pointing to a <see cref="ScopeEntity"/> object, e.g. a
/// machine) over time buckets of <see cref="BucketSeconds"/>, with hysteresis (<see cref="Deadband"/>) and an on-delay
/// (<see cref="OnDelaySeconds"/>).</item>
/// <item><b>Entity</b> (on an <see cref="EntityAttribute"/> class): <see cref="AlarmCondition.Criteria"/> — every object matching the
/// criteria JSON has an active alarm (re-checked on change and periodically, so time-based criteria like <c>now</c> work).</item>
/// </list>
/// A caller sees an alarm only when it can read the scope object (object permissions apply; for telemetry rules also the member) and no
/// role hides the rule (<c>DenyAlarm</c>). Captions and messages are translatable: <c>alarm:{RuleId}</c> and <c>alarm:{RuleId}.message</c>.
/// <code>
/// [Alarm("HighVibration", AlarmCondition.Above, Member = nameof(Vibration), High = 5, Deadband = 0.5, OnDelaySeconds = 120,
///     Scope = nameof(MachineId), ScopeEntity = typeof(Asset), Severity = AlarmSeverity.Critical,
///     Message = "Vibration {value} mm/s on {scope} (limit {threshold})")]
/// [Alarm("Overdue", AlarmCondition.Criteria, Criteria = """{"field":"DueOn","op":"lt","var":"today"}""")]
/// </code>
/// </summary>
/// <param name="name">Rule id within the class: a C# identifier (rule id <c>{EntityId}.{name}</c>).</param>
/// <param name="condition">What the rule watches.</param>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = true)]
public sealed class AlarmAttribute(string name, AlarmCondition condition) : Attribute
{
    public string Name { get; } = name;
    public AlarmCondition Condition { get; } = condition;
    /// <summary>Caption; default: the name split into words.</summary>
    public string? Caption { get; set; }
    public AlarmSeverity Severity { get; set; } = AlarmSeverity.Warning;
    /// <summary>
    /// Message template (at most 300 characters). Telemetry placeholders: <c>{value}</c>, <c>{threshold}</c>, <c>{low}</c>, <c>{high}</c>,
    /// <c>{scope}</c>; entity placeholders: <c>{scope}</c> (the object's display value) and stored member names (shown only to callers who
    /// may read the member). Default: the caption.
    /// </summary>
    public string? Message { get; set; }
    /// <summary>Roles that may acknowledge and shelve this rule's alarms (in addition to <c>AllowAlarms</c> and administrative roles).</summary>
    public string[]? Roles { get; set; }

    /// <summary>Telemetry: the numeric member watched (not used by <see cref="AlarmCondition.NoData"/>).</summary>
    public string? Member { get; set; }
    /// <summary>Upper limit (<see cref="AlarmCondition.Above"/>, <see cref="AlarmCondition.OutsideRange"/>) or the rate per minute
    /// (<see cref="AlarmCondition.RateOfChange"/>).</summary>
    public double High { get; set; } = double.NaN;
    /// <summary>Lower limit (<see cref="AlarmCondition.Below"/>, <see cref="AlarmCondition.OutsideRange"/>).</summary>
    public double Low { get; set; } = double.NaN;
    /// <summary>Hysteresis: an active alarm clears only once the value is back inside the limit by this margin. Default 0.</summary>
    public double Deadband { get; set; }
    /// <summary>The condition must hold this long (seconds, 0..86400) before the alarm is raised. Default 0.</summary>
    public int OnDelaySeconds { get; set; }
    /// <summary>Evaluation bucket (seconds, 10..3600): readings are aggregated per bucket and scope object. Default 60.</summary>
    public int BucketSeconds { get; set; } = 60;
    /// <summary>The bucket aggregate compared with the limits: Avg (default), Min, Max or Last.</summary>
    public TrendAggregate Aggregate { get; set; } = TrendAggregate.Avg;
    /// <summary><see cref="AlarmCondition.NoData"/>: silence (seconds, 60..604800) after which a scope object is stale.</summary>
    public int StaleSeconds { get; set; }
    /// <summary><see cref="AlarmCondition.NoData"/>: what silence is measured against. Default <see cref="AlarmStaleReference.WallClock"/>.</summary>
    public AlarmStaleReference StaleReference { get; set; }
    /// <summary>Telemetry: the Guid member holding the id of the <see cref="ScopeEntity"/> object the alarm is about (required).</summary>
    public string? Scope { get; set; }
    /// <summary>Telemetry: the [Entity] class of the scope objects (their detail view gets an "Alarms" tab).</summary>
    public Type? ScopeEntity { get; set; }

    /// <summary>Entities: the criteria JSON (wire format of the query API) an object must match to have an active alarm.</summary>
    public string? Criteria { get; set; }

    /// <summary>Telemetry: raise only during working time of the scope object's work calendar (<see cref="AlarmCalendar.WorkingTime"/>);
    /// the scope entity needs a business zone. An active alarm still clears outside working time.</summary>
    public AlarmCalendar Calendar { get; set; }

    /// <summary>Telemetry: raise only during these shifts of the scope object's calendar (shift names; implies working time).</summary>
    public string[]? Shifts { get; set; }
}
