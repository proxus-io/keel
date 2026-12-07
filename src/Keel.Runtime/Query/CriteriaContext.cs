using Keel.Security;

namespace Keel.Runtime.Query;

/// <summary>
/// Per-request values for criteria variables: <c>currentUserId</c>, <c>currentTenantId</c>, <c>now</c> (UTC request start)
/// and <c>today</c> (UTC date of <c>now</c>). The tenant is also the mandatory tenant predicate of every query.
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
    public DateOnly Today => DateOnly.FromDateTime(NowUtc.UtcDateTime);

    /// <summary>The object sets the request's filter references (<see cref="Keel.Criteria.InSetNode"/>), resolved for this caller by
    /// <see cref="ObjectSets.ObjectSetResolver"/>; null when there are none (an <c>inSet</c> then fails like an unknown set).</summary>
    public ObjectSets.ResolvedObjectSets? Sets { get; init; }

    public static CriteriaContext For(CurrentUser user, DateTimeOffset now) => new(user.UserId, user.TenantId, now);

    // Offsets are whole minutes, so dropping sub-microsecond ticks of the local value drops the same ticks of the UTC value.
    private static DateTimeOffset TruncateToMicroseconds(DateTimeOffset value) =>
        new(value.Ticks - value.Ticks % TimeSpan.TicksPerMicrosecond, value.Offset);
}
