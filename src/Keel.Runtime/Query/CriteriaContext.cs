using Keel.Security;

namespace Keel.Runtime.Query;

/// <summary>
/// Per-request values for criteria variables: <c>currentUserId</c>, <c>currentTenantId</c>, <c>now</c> (UTC request start)
/// and <c>today</c> (the local date of <c>now</c> in the anchor zone, <see cref="Time"/>; relative periods are cut there too). The tenant
/// is also the mandatory tenant predicate of every query.
/// <see cref="Now"/> is truncated to microseconds (PostgreSQL <c>timestamptz</c> precision) so a value stamped from it (session /
/// logic <c>Now</c>) equals the stored value. Clock resolution differs by OS (Linux 100 ns, macOS 1 µs): without this a stamp
/// written on Linux reads back different and a flush rebase sees a change.
/// </summary>
public sealed record CriteriaContext(Guid UserId, Guid TenantId, DateTimeOffset Now)
{
    private readonly DateTimeOffset _now = TruncateToMicroseconds(Now);

    /// <summary>The request start (offset kept), truncated to microseconds.</summary>
    public DateTimeOffset Now
    {
        get => _now;
        init => _now = TruncateToMicroseconds(value);
    }

    public DateTimeOffset NowUtc => _now.ToUniversalTime();
    /// <summary>The anchor zone and week start of relative dates (default UTC, Monday): the viewer's for user requests, the tenant's for
    /// system sessions.</summary>
    public Keel.Runtime.Time.TimeAnchor Time { get; init; } = Keel.Runtime.Time.TimeAnchor.Utc;

    /// <summary>Per-row business zones (<see cref="BusinessTime.ZoneMode.Business"/>, default) or always the anchor.</summary>
    public BusinessTime.ZoneMode ZoneMode { get; init; }

    /// <summary>The tenant's zones and work calendars for per-row business time; null = not loaded (system sessions): relative dates use
    /// the anchor and calendar periods <see cref="WorkCalendar"/> (or none).</summary>
    public BusinessTime.BusinessTimeSnapshot? Business { get; init; }

    /// <summary>The work calendar of calendar periods (<c>thisShift</c>, <c>productionDay</c>) in the anchor zone; null = the organization's
    /// default calendar of <see cref="Business"/>, else none (production days from midnight, no shifts).</summary>
    public Keel.Runtime.Time.WorkCalendar? WorkCalendar { get; init; }

    /// <summary>The calendar calendar periods use: <see cref="WorkCalendar"/>, the default of <see cref="Business"/>, or none.</summary>
    public Keel.Runtime.Time.WorkCalendar Calendar => WorkCalendar ?? Business?.Calendar(null) ?? Keel.Runtime.Time.WorkCalendar.None;

    /// <summary>The local date of <see cref="Now"/> in the anchor zone.</summary>
    public DateOnly Today => Time.LocalDate(NowUtc);

    /// <summary>The UTC instant where <see cref="Today"/> starts in the anchor zone (DateTime <c>today</c>).</summary>
    public DateTimeOffset TodayStartUtc => Time.StartOf(Today);

    /// <summary>The object sets the request's filter references (<see cref="Keel.Criteria.InSetNode"/>), resolved for this caller by
    /// <see cref="ObjectSets.ObjectSetResolver"/>; null when there are none (an <c>inSet</c> then fails like an unknown set).</summary>
    public ObjectSets.ResolvedObjectSets? Sets { get; init; }

    /// <summary>The PostgreSQL ICU collation of user-facing text sorting (<c>ORDER BY</c> and the keyset comparison of row pages, lookups,
    /// group keys and exports), e.g. <c>tr-x-icu</c>; null = Unicode code point order (<c>"C"</c>). Equality, uniqueness, filters and
    /// system queries always stay in code point order. Only names read from <c>pg_collation</c> are set here.</summary>
    public string? SortCollation { get; init; }

    public static CriteriaContext For(CurrentUser user, DateTimeOffset now) => new(user.UserId, user.TenantId, now);

    // Offsets are whole minutes, so dropping sub-microsecond ticks of the local value drops the same ticks of the UTC value.
    private static DateTimeOffset TruncateToMicroseconds(DateTimeOffset value) =>
        new(value.Ticks - value.Ticks % TimeSpan.TicksPerMicrosecond, value.Offset);
}
