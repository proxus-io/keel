using System.Collections.Concurrent;
using Keel.Metadata;
using Keel.Runtime;
using Keel.Runtime.BusinessTime;
using Keel.Runtime.Query;
using Keel.Runtime.Security;
using Keel.Runtime.Time;

namespace Keel.AspNetCore.BusinessTime;

/// <summary>The business zone and work calendar of one object: <see cref="FromObject"/> is false when the organization zone applies.</summary>
public sealed record BusinessTimeOf(TimeZoneInfo Zone, bool FromObject, string? CalendarName, BusinessClock Clock)
{
    public string ZoneId => KeelTimeZones.IdOf(Zone);
}

/// <summary>
/// Business time for server code (logic, actions, alarms, ingest): the zone and calendar of an object through its business-zone path and
/// the calendar answers (<c>productionDate</c>, <c>shiftAt</c>, <c>shiftsBetween</c>, <c>isWorkingDay</c>). System mode: the true values,
/// tenant-bound; answers are cached per object for <see cref="CacheSeconds"/> (a zone or calendar change on this node clears the tenant).
/// Inject it (singleton) or use <see cref="KeelRuntime.BusinessTime"/>.
/// </summary>
public sealed class KeelBusinessTime(KeelRuntime runtime)
{
    public const int CacheSeconds = 60;
    private const int MaxCached = 100_000;
    private readonly ConcurrentDictionary<(Guid Tenant, string Entity, Guid Id), (string? Zone, string? Calendar, long Expires)> _keys = new();

    /// <summary>The business time of objects <paramref name="ids"/> of <paramref name="entity"/> (a telemetry entity resolves through its
    /// scope entity); objects that do not exist get the organization zone and default calendar.</summary>
    public async Task<IReadOnlyDictionary<Guid, BusinessTimeOf>> ResolveAsync(Guid tenant, EntityDescriptor entity, IReadOnlyCollection<Guid> ids,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(ids);
        var target = Target(entity);
        var now = runtime.Time.GetTimestamp();
        var missing = ids.Where(id => !(_keys.TryGetValue((tenant, target.Id, id), out var k) && k.Expires > now)).Distinct().ToList();
        var context = new CriteriaContext(Guid.Empty, tenant, runtime.Time.GetUtcNow()) { Time = await runtime.TenantAnchorAsync(tenant, ct) };
        for (var i = 0; i < missing.Count; i += Keel.Runtime.Sql.SqlCompiler.MaxBusinessKeyIds)
        {
            var chunk = missing.Skip(i).Take(Keel.Runtime.Sql.SqlCompiler.MaxBusinessKeyIds).ToList();
            var spec = runtime.Postgres.Compiler.BuildBusinessKeys(target, chunk, null, context);
            var found = new HashSet<Guid>();
            foreach (var row in await runtime.Postgres.ReadRowsAsync(spec, context, ct))
            {
                found.Add(row[0].AsGuid);
                Remember(tenant, target.Id, row[0].AsGuid, row[1].IsNull ? null : row[1].AsString, row[2].IsNull ? null : row[2].AsString, now);
            }
            foreach (var id in chunk.Where(id => !found.Contains(id))) Remember(tenant, target.Id, id, null, null, now);
        }
        var snapshot = await runtime.BusinessTimeAsync(tenant, ct);
        var result = new Dictionary<Guid, BusinessTimeOf>();
        foreach (var id in ids)
        {
            var (zone, calendar, _) = _keys.TryGetValue((tenant, target.Id, id), out var k) ? k : (null, null, 0L);
            result[id] = Of(zone, calendar, context.Time.Zone, snapshot);
        }
        return result;
    }

    /// <summary>Telemetry stamps (<see cref="BusinessStamp"/>) of scope objects of <paramref name="telemetry"/> for ingest and backfill.</summary>
    public BusinessStampResolver StampResolver(Guid tenant, EntityDescriptor telemetry) => async (ids, ct) =>
    {
        var resolved = await ResolveAsync(tenant, telemetry, ids, ct);
        return resolved.ToDictionary(p => p.Key, p => new BusinessStamp(p.Value.ZoneId, p.Value.CalendarName ?? "", p.Value.Clock));
    };

    /// <summary>The business time of one object (system mode).</summary>
    public async Task<BusinessTimeOf> ResolveAsync(Guid tenant, string entityId, Guid id, CancellationToken ct = default)
    {
        var entity = runtime.Registry.Find(entityId) ?? throw new KeelNotFoundException("Unknown entity.");
        return (await ResolveAsync(tenant, entity, [id], ct))[id];
    }

    /// <summary>The production date of <paramref name="at"/> at the object's site.</summary>
    public async Task<DateOnly> ProductionDateAsync(Guid tenant, string entityId, Guid id, DateTimeOffset at, CancellationToken ct = default) =>
        (await ResolveAsync(tenant, entityId, id, ct)).Clock.ProductionDate(at);

    /// <summary>The shift occurrence at <paramref name="at"/> at the object's site, or null.</summary>
    public async Task<ShiftOccurrence?> ShiftAtAsync(Guid tenant, string entityId, Guid id, DateTimeOffset at, CancellationToken ct = default) =>
        (await ResolveAsync(tenant, entityId, id, ct)).Clock.ShiftAt(at);

    /// <summary>The shift occurrences overlapping <c>[from, to)</c> at the object's site (at most <see cref="BusinessClock.MaxShifts"/>).</summary>
    public async Task<IReadOnlyList<ShiftOccurrence>> ShiftsBetweenAsync(Guid tenant, string entityId, Guid id, DateTimeOffset from, DateTimeOffset to,
        CancellationToken ct = default) =>
        (await ResolveAsync(tenant, entityId, id, ct)).Clock.ShiftsBetween(from, to, BusinessClock.MaxShifts, out _);

    /// <summary>True when production date <paramref name="date"/> is a working day at the object's site.</summary>
    public async Task<bool> IsWorkingDayAsync(Guid tenant, string entityId, Guid id, DateOnly date, CancellationToken ct = default) =>
        (await ResolveAsync(tenant, entityId, id, ct)).Clock.IsWorkingDay(date);

    /// <summary>
    /// The business time of one object as <paramref name="permissions"/> sees it (REST, MCP): the object must be readable (else 404); a
    /// hop, zone or calendar the caller cannot read falls back to the organization zone / default calendar without revealing anything.
    /// </summary>
    internal async Task<BusinessTimeOf> ResolveForCallerAsync(EntityDescriptor entity, Guid id, EffectivePermissions permissions,
        CriteriaContext context, TimeZoneInfo tenantZone, CancellationToken ct)
    {
        if (BusinessZonePath.Of(runtime.Registry, entity) is null || entity.Kind != EntityKind.Entity) throw new KeelNotFoundException();
        var spec = runtime.Postgres.Compiler.BuildBusinessKeys(entity, [id], permissions.For(entity), context);
        var rows = await runtime.Postgres.ReadRowsAsync(spec, context, ct);
        if (rows.Count == 0) throw new KeelNotFoundException();
        var snapshot = context.Business ?? await runtime.BusinessTimeAsync(context.TenantId, ct);
        return Of(rows[0][1].IsNull ? null : rows[0][1].AsString, rows[0][2].IsNull ? null : rows[0][2].AsString, tenantZone, snapshot);
    }

    /// <summary>Drops cached object zones of <paramref name="tenant"/>.</summary>
    public void Invalidate(Guid tenant)
    {
        foreach (var key in _keys.Keys)
            if (key.Tenant == tenant) _keys.TryRemove(key, out _);
    }

    private EntityDescriptor Target(EntityDescriptor entity)
    {
        var path = BusinessZonePath.Of(runtime.Registry, entity) ?? throw new KeelQueryException($"'{entity.Caption}' has no business zone.");
        return path.Scope?.Entity ?? path.Entity;
    }

    private void Remember(Guid tenant, string entity, Guid id, string? zone, string? calendar, long now)
    {
        if (_keys.Count > MaxCached) _keys.Clear();
        _keys[(tenant, entity, id)] = (zone, calendar, now + CacheSeconds * runtime.Time.TimestampFrequency);
    }

    private static BusinessTimeOf Of(string? zone, string? calendar, TimeZoneInfo tenantZone, BusinessTimeSnapshot snapshot)
    {
        var info = zone is null ? null : KeelTimeZones.Find(zone);
        var resolved = snapshot.Calendar(calendar);
        var name = resolved.Name.Length == 0 ? null : resolved.Name;
        return new BusinessTimeOf(info ?? tenantZone, info is not null, name, new BusinessClock(info ?? tenantZone, resolved));
    }
}
