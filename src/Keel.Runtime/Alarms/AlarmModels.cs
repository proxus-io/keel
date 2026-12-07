namespace Keel.Runtime.Alarms;

/// <summary>
/// The lifecycle of an alarm instance: <see cref="Active"/> (condition present, not acknowledged) → <see cref="Acknowledged"/> (present,
/// acknowledged) → <see cref="Cleared"/> (condition gone, still unacknowledged) → <see cref="Closed"/> (gone and acknowledged; archived).
/// A condition that returns while the instance is still open re-activates it (one open instance per rule and scope object).
/// </summary>
public enum AlarmState : byte
{
    Active = 0,
    Acknowledged = 1,
    Cleared = 2,
    Closed = 3,
}

/// <summary>Timeline entries of an alarm (<c>keel.alarm_event.kind</c>).</summary>
public enum AlarmEventKind : byte
{
    Raise = 0,
    Acknowledge = 1,
    Clear = 2,
    Shelve = 3,
    Unshelve = 4,
    Comment = 5,
    Close = 6,
    /// <summary>The condition returned while the instance was still open (occurrences + 1).</summary>
    Reraise = 7,
}

/// <summary>Wire names of the enums (API, SSE, OpenAPI).</summary>
public static class AlarmNames
{
    public static string State(AlarmState s) => s switch
    {
        AlarmState.Active => "active",
        AlarmState.Acknowledged => "acknowledged",
        AlarmState.Cleared => "cleared",
        _ => "closed",
    };

    public static AlarmState? ParseState(string s) => s switch
    {
        "active" => AlarmState.Active,
        "acknowledged" => AlarmState.Acknowledged,
        "cleared" => AlarmState.Cleared,
        "closed" => AlarmState.Closed,
        _ => null,
    };

    public static string Severity(AlarmSeverity s) => s switch
    {
        AlarmSeverity.Info => "info",
        AlarmSeverity.Warning => "warning",
        _ => "critical",
    };

    public static AlarmSeverity? ParseSeverity(string s) => s switch
    {
        "info" => AlarmSeverity.Info,
        "warning" => AlarmSeverity.Warning,
        "critical" => AlarmSeverity.Critical,
        _ => null,
    };

    public static string Event(AlarmEventKind k) => k switch
    {
        AlarmEventKind.Raise => "raise",
        AlarmEventKind.Acknowledge => "ack",
        AlarmEventKind.Clear => "clear",
        AlarmEventKind.Shelve => "shelve",
        AlarmEventKind.Unshelve => "unshelve",
        AlarmEventKind.Comment => "comment",
        AlarmEventKind.Close => "close",
        _ => "reraise",
    };

    public static string Condition(AlarmCondition c) => c switch
    {
        AlarmCondition.Above => "above",
        AlarmCondition.Below => "below",
        AlarmCondition.OutsideRange => "outsideRange",
        AlarmCondition.RateOfChange => "rateOfChange",
        AlarmCondition.NoData => "noData",
        _ => "criteria",
    };
}

/// <summary>A stored alarm instance (<c>keel.alarm</c>).</summary>
public sealed record AlarmInstance
{
    public required Guid Id { get; init; }
    public required string RuleId { get; init; }
    public required string ScopeEntityId { get; init; }
    public required Guid ScopeId { get; init; }
    public AlarmSeverity Severity { get; init; }
    public AlarmState State { get; init; }
    public DateTimeOffset RaisedAt { get; init; }
    public DateTimeOffset LastRaisedAt { get; init; }
    public DateTimeOffset? ClearedAt { get; init; }
    public DateTimeOffset? AcknowledgedAt { get; init; }
    public Guid? AcknowledgedBy { get; init; }
    public DateTimeOffset? ClosedAt { get; init; }
    public DateTimeOffset? ShelvedUntil { get; init; }
    public int Occurrences { get; init; } = 1;
    /// <summary>The watched value when (re-)raised (telemetry rules).</summary>
    public double? Value { get; init; }
    /// <summary>The scope object's display value when (re-)raised (shown only to callers who may read the display member).</summary>
    public string? ScopeName { get; init; }
    /// <summary>Entity rules: member values for the message placeholders (JSON object of strings), masked per caller.</summary>
    public string? Values { get; init; }
    public long Version { get; init; } = 1;

    public bool IsOpen => State != AlarmState.Closed;
    public bool IsConditionActive => State is AlarmState.Active or AlarmState.Acknowledged;
    public bool IsShelved(DateTimeOffset now) => ShelvedUntil is { } until && until > now;
}

/// <summary>A timeline entry (<c>keel.alarm_event</c>).</summary>
public sealed record AlarmEventRecord(Guid Id, Guid AlarmId, DateTimeOffset At, AlarmEventKind Kind, Guid? UserId, string? UserName,
    string? Comment, double? Value, DateTimeOffset? ShelvedUntil);
