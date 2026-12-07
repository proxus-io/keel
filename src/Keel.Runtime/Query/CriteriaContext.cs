using Keel.Security;

namespace Keel.Runtime.Query;

/// <summary>
/// Per-request values for criteria variables: <c>currentUserId</c>, <c>currentTenantId</c>, <c>now</c> (UTC request start)
/// and <c>today</c> (UTC date of <c>now</c>). The tenant is also the mandatory tenant predicate of every query.
/// </summary>
public sealed record CriteriaContext(Guid UserId, Guid TenantId, DateTimeOffset Now)
{
    public DateTimeOffset NowUtc { get; } = Now.ToUniversalTime();
    public DateOnly Today => DateOnly.FromDateTime(NowUtc.UtcDateTime);

    /// <summary>The object sets the request's filter references (<see cref="Keel.Criteria.InSetNode"/>), resolved for this caller by
    /// <see cref="ObjectSets.ObjectSetResolver"/>; null when there are none (an <c>inSet</c> then fails like an unknown set).</summary>
    public ObjectSets.ResolvedObjectSets? Sets { get; init; }

    public static CriteriaContext For(CurrentUser user, DateTimeOffset now) => new(user.UserId, user.TenantId, now);
}
