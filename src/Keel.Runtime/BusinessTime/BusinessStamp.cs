using Keel.Runtime.Time;

namespace Keel.Runtime.BusinessTime;

/// <summary>
/// What telemetry stores per row for a business zone (ClickHouse <c>business_zone</c>, <c>work_calendar</c>, <c>production_date</c>,
/// <c>shift</c>): the effective zone (the site's, else the organization's at ingest), the calendar name ("" = none) and the clock that
/// derives production date and shift. History is frozen: a later zone or calendar change does not touch stored rows until re-derived.
/// </summary>
public sealed record BusinessStamp(string Zone, string Calendar, BusinessClock Clock)
{
    /// <summary>Production date and shift name ("" outside shifts) of the instant <paramref name="at"/>.</summary>
    public (DateOnly ProductionDate, string Shift) Derive(DateTimeOffset at) =>
        (Clock.ProductionDate(at), Clock.ShiftAt(at)?.Name ?? "");
}

/// <summary>Resolves the stamps of scope objects (ids of the telemetry entity's scope member) of one tenant.</summary>
public delegate Task<IReadOnlyDictionary<Guid, BusinessStamp>> BusinessStampResolver(IReadOnlyCollection<Guid> scopeIds, CancellationToken ct);

/// <summary>ClickHouse columns derived at ingest for telemetry with a business zone.</summary>
public static class BusinessTimeColumns
{
    public const string Zone = "business_zone", Calendar = "work_calendar", ProductionDate = "production_date", Shift = "shift";
}
