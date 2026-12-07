namespace Keel.Metadata;

/// <summary>
/// An alarm rule of an entity or telemetry class (<see cref="AlarmAttribute"/>; generated, never built by reflection). Member references
/// are indexes into the declaring entity's <see cref="EntityDescriptor.Members"/>.
/// </summary>
public sealed class AlarmRuleDescriptor
{
    /// <summary>Stable id: <c>{EntityId}.{Name}</c> (also the translation key <c>alarm:{Id}</c>).</summary>
    public required string Id { get; init; }
    public required string Name { get; init; }
    /// <summary>The declaring entity (telemetry or stored entity).</summary>
    public required string EntityId { get; init; }
    public required string Caption { get; init; }
    public required AlarmCondition Condition { get; init; }
    public AlarmSeverity Severity { get; init; } = AlarmSeverity.Warning;
    /// <summary>Message template (see <see cref="AlarmAttribute.Message"/>); null = the caption.</summary>
    public string? Message { get; init; }
    /// <summary>Roles that may acknowledge and shelve this rule's alarms.</summary>
    public IReadOnlyList<string> Roles { get; init; } = [];

    /// <summary>Telemetry: the watched numeric member (index); -1 for no-data and entity rules.</summary>
    public int Member { get; init; } = -1;
    public double? High { get; init; }
    public double? Low { get; init; }
    public double Deadband { get; init; }
    public int OnDelaySeconds { get; init; }
    public int BucketSeconds { get; init; } = 60;
    public TrendAggregate Aggregate { get; init; }
    public int StaleSeconds { get; init; }
    public AlarmStaleReference StaleReference { get; init; }
    /// <summary>Telemetry: the Guid member holding the scope object id (index); -1 for entity rules (the object is its own scope).</summary>
    public int Scope { get; init; } = -1;
    /// <summary>The entity whose objects the alarms are about: the scope entity (telemetry) or the declaring entity itself.</summary>
    public required string ScopeEntityId { get; init; }
    /// <summary>Entity rules: the criteria JSON.</summary>
    public string? Criteria { get; init; }
    /// <summary>Telemetry: <see cref="AlarmCalendar.WorkingTime"/> raises only during a shift of the scope object's calendar.</summary>
    public AlarmCalendar Calendar { get; init; }
    /// <summary>Telemetry: raise only during these shifts (empty = any shift when <see cref="Calendar"/> is working time).</summary>
    public IReadOnlyList<string> Shifts { get; init; } = [];
    /// <summary>True when the rule is limited to working time or shifts.</summary>
    public bool UsesCalendar => Calendar != AlarmCalendar.Always || Shifts.Count > 0;

    public bool IsTelemetry => Condition != AlarmCondition.Criteria;
}
