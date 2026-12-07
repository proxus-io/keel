namespace Keel.Runtime.Schedules;

/// <summary>A report delivered on a recurrence, or a subscription checked on one.</summary>
public enum ScheduleKind : byte { Report = 1, Subscription = 2 }

/// <summary>What a schedule reads.</summary>
public enum ScheduleSourceType : byte { Export, Dashboard, Alarms, ObjectSet, Watch }

/// <summary>Outcome of one run (stored as <c>last_status</c>).</summary>
public enum ScheduleRunStatus : byte { Ok = 1, Empty = 2, Failed = 3, Skipped = 4, Paused = 5 }

/// <summary>
/// The source of a schedule. <see cref="ScheduleSourceType.Export"/>: a list export of <see cref="Entity"/> with a query
/// (<see cref="QueryJson"/>: filter, sort, select; an object set is <c>{"inSet":..}</c> in the filter, a saved variant its state at
/// scheduling time). <see cref="ScheduleSourceType.Dashboard"/>: a KPI snapshot of <see cref="Dashboard"/>.
/// <see cref="ScheduleSourceType.Alarms"/>: open alarms (reports: digest) or newly raised ones (subscriptions), from
/// <see cref="MinSeverity"/>, optionally of one scope. <see cref="ScheduleSourceType.ObjectSet"/>: rows entering the set <see cref="Set"/>.
/// <see cref="ScheduleSourceType.Watch"/>: state-machine transitions of <see cref="Ids"/> or of the objects matching <see cref="FilterJson"/>.
/// </summary>
public sealed record ScheduleSource(ScheduleSourceType Type)
{
    public string? Entity { get; init; }
    public string? QueryJson { get; init; }
    public string? Label { get; init; }
    public string? Dashboard { get; init; }
    public string? MinSeverity { get; init; }
    public string? ScopeEntity { get; init; }
    public Guid? Scope { get; init; }
    public string? Set { get; init; }
    public IReadOnlyList<Guid>? Ids { get; init; }
    public string? FilterJson { get; init; }

    public static string TypeName(ScheduleSourceType type) => type switch
    {
        ScheduleSourceType.Export => "export",
        ScheduleSourceType.Dashboard => "dashboard",
        ScheduleSourceType.Alarms => "alarms",
        ScheduleSourceType.ObjectSet => "objectSet",
        _ => "watch",
    };

    /// <summary>Which source types each kind accepts.</summary>
    public static bool Allowed(ScheduleKind kind, ScheduleSourceType type) => kind == ScheduleKind.Report
        ? type is ScheduleSourceType.Export or ScheduleSourceType.Dashboard or ScheduleSourceType.Alarms
        : type is ScheduleSourceType.Alarms or ScheduleSourceType.ObjectSet or ScheduleSourceType.Watch;
}

/// <summary>A validated create / update body of <c>/api/schedules</c>.</summary>
public sealed record ScheduleInput(ScheduleKind Kind, string Name, ScheduleSource Source, string Format, Recurrence Recurrence,
    IReadOnlyList<Guid> Recipients, bool Email, bool Enabled);

/// <summary>A stored schedule.</summary>
public sealed record StoredSchedule
{
    public required Guid TenantId { get; init; }
    public required Guid Id { get; init; }
    public required Guid OwnerId { get; init; }
    public required string OwnerName { get; init; }
    public required ScheduleKind Kind { get; init; }
    public required string Name { get; init; }
    public required bool Enabled { get; init; }
    public string? PausedReason { get; init; }
    public required ScheduleSource Source { get; init; }
    public required string Format { get; init; }
    public required Recurrence Recurrence { get; init; }
    public required IReadOnlyList<Guid> Recipients { get; init; }
    public required bool Email { get; init; }
    public required string StateJson { get; init; }
    public DateTimeOffset? NextRunAt { get; init; }
    public DateTimeOffset? LastRunAt { get; init; }
    public ScheduleRunStatus? LastStatus { get; init; }
    public string? LastMessage { get; init; }
    public int Failures { get; init; }
    public required long Version { get; init; }
    public required DateTimeOffset CreatedAt { get; init; }
    public required DateTimeOffset UpdatedAt { get; init; }

    public static string StatusName(ScheduleRunStatus status) => status switch
    {
        ScheduleRunStatus.Ok => "ok",
        ScheduleRunStatus.Empty => "empty",
        ScheduleRunStatus.Failed => "failed",
        ScheduleRunStatus.Skipped => "skipped",
        _ => "paused",
    };
}

/// <summary>Why a schedule stopped running by itself (<c>paused_reason</c>).</summary>
public static class SchedulePause
{
    /// <summary>Paused by a user.</summary>
    public const string Manual = "manual";
    /// <summary>The owner may no longer schedule, or can no longer read the source.</summary>
    public const string Forbidden = "forbidden";
    /// <summary>The owner was deactivated or is unknown to the user directory.</summary>
    public const string Inactive = "inactive";
    /// <summary>Too many consecutive failures.</summary>
    public const string Failures = "failures";
}
