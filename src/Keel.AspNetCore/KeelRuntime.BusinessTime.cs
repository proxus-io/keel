using System.Collections.Concurrent;
using Keel.Data.Postgres.BusinessTime;
using Keel.Runtime.BusinessTime;
using Keel.Runtime.Query;

namespace Keel.AspNetCore;

/// <summary>
/// The per-tenant <see cref="BusinessTimeSnapshot"/> (zones in use, work calendars) behind per-row business time, cached for
/// <see cref="BusinessTimeSeconds"/>. A commit that writes a zone or calendar member, and every calendar write, drops the tenant's entry
/// in this process at once; other nodes see the change within the cache period (like settings).
/// </summary>
public sealed partial class KeelRuntime
{
    public const int BusinessTimeSeconds = 30;
    private const int MaxBusinessTenants = 10_000;
    private readonly ConcurrentDictionary<Guid, (BusinessTimeSnapshot Snapshot, long Expires)> _businessTime = new();
    private bool? _usesBusinessTime;
    private BusinessTime.KeelBusinessTime? _businessService;

    /// <summary>Business time of objects for server code (zones, calendars, shifts); see <see cref="BusinessTime.KeelBusinessTime"/>.</summary>
    public BusinessTime.KeelBusinessTime BusinessTime => _businessService ??= new BusinessTime.KeelBusinessTime(this);

    /// <summary>True when some entity has a business zone (otherwise no snapshot is ever loaded).</summary>
    public bool UsesBusinessTime => _usesBusinessTime ??= Registry.Entities.Any(e => e.BusinessZone is not null)
        && Options.PostgresConnectionString is not null;

    /// <summary>The tenant's snapshot (cached); empty when no entity has a business zone or PostgreSQL is not configured.</summary>
    public async ValueTask<BusinessTimeSnapshot> BusinessTimeAsync(Guid tenant, CancellationToken ct = default)
    {
        if (!UsesBusinessTime) return BusinessTimeSnapshot.Empty;
        var now = Time.GetTimestamp();
        if (_businessTime.TryGetValue(tenant, out var cached) && cached.Expires > now) return cached.Snapshot;
        var context = new CriteriaContext(Guid.Empty, tenant, Time.GetUtcNow());
        var snapshot = await new PgWorkCalendarStore(Postgres.DataSource).SnapshotAsync(context, Registry, ct);
        if (_businessTime.Count > MaxBusinessTenants) _businessTime.Clear();
        _businessTime[tenant] = (snapshot, now + BusinessTimeSeconds * Time.TimestampFrequency);
        return snapshot;
    }

    /// <summary>Drops the tenant's cached snapshot (zone / calendar member writes, calendar writes).</summary>
    public void InvalidateBusinessTime(Guid tenant)
    {
        _businessTime.TryRemove(tenant, out _);
        _businessService?.Invalidate(tenant);
    }
}
