using System.Collections.Concurrent;
using Keel.Metadata;

namespace Keel.Runtime.BusinessTime;

/// <summary>One hop of a business-zone path: the reference member of <see cref="From"/> pointing to <see cref="To"/>.</summary>
public sealed record ZoneHop(EntityDescriptor From, MemberDescriptor Reference, EntityDescriptor To);

/// <summary>
/// The resolved business-zone path of an entity (<see cref="BusinessZoneDescriptor"/> against the registry): the hops to the zone entity,
/// the zone member and the work calendar member of every entity on the path (nearest non-empty wins). Telemetry entities resolve to the
/// path of their scope entity (<see cref="IsTelemetry"/>; their rows carry the derived columns instead).
/// </summary>
public sealed class BusinessZonePath
{
    private static readonly ConcurrentDictionary<EntityDescriptor, BusinessZonePath?> Cache = new(ReferenceEqualityComparer.Instance);

    private BusinessZonePath(EntityDescriptor entity, IReadOnlyList<ZoneHop> hops, EntityDescriptor zoneEntity, MemberDescriptor zoneMember,
        BusinessZoneDescriptor descriptor, BusinessZonePath? scope)
    {
        Entity = entity;
        Hops = hops;
        ZoneEntity = zoneEntity;
        ZoneMember = zoneMember;
        Descriptor = descriptor;
        Scope = scope;
        var chain = new List<EntityDescriptor> { entity };
        chain.AddRange(hops.Select(h => h.To));
        Chain = chain;
        CalendarMembers = [.. chain.Select(e => e.Members.FirstOrDefault(m => m.WorkCalendar))];
    }

    public EntityDescriptor Entity { get; }
    public BusinessZoneDescriptor Descriptor { get; }
    public IReadOnlyList<ZoneHop> Hops { get; }
    /// <summary>The entity itself, then the target of every hop (the last one is <see cref="ZoneEntity"/>).</summary>
    public IReadOnlyList<EntityDescriptor> Chain { get; }
    public EntityDescriptor ZoneEntity { get; }
    public MemberDescriptor ZoneMember { get; }
    /// <summary>The [WorkCalendar] member of each entity of <see cref="Chain"/> (null where none).</summary>
    public IReadOnlyList<MemberDescriptor?> CalendarMembers { get; }
    /// <summary>Telemetry: the scope entity's path (rows store <c>business_zone</c> / <c>work_calendar</c> / <c>production_date</c> /
    /// <c>shift</c>, derived at ingest).</summary>
    public BusinessZonePath? Scope { get; }
    public bool IsTelemetry => Scope is not null;
    /// <summary>True when some entity on the path has a work calendar member.</summary>
    public bool HasCalendar => (Scope ?? this).CalendarMembers.Any(m => m is not null);

    /// <summary>The path of <paramref name="entity"/>, or null when it has no (resolvable) business zone.</summary>
    public static BusinessZonePath? Of(ModelRegistry registry, EntityDescriptor entity)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(entity);
        if (entity.BusinessZone is null) return null;
        return Cache.GetOrAdd(entity, static (e, r) => Build(r, e), registry);
    }

    private static BusinessZonePath? Build(ModelRegistry registry, EntityDescriptor entity)
    {
        var d = entity.BusinessZone!;
        if (d.Source == BusinessZoneSource.Scope)
        {
            var scopeEntity = d.ScopeEntityId is null ? null : registry.Find(d.ScopeEntityId);
            var scope = scopeEntity is null ? null : Of(registry, scopeEntity);
            return scope is null ? null : new BusinessZonePath(entity, [], scope.ZoneEntity, scope.ZoneMember, d, scope);
        }
        var hops = new List<ZoneHop>();
        var current = entity;
        foreach (var step in d.Steps)
        {
            var member = current.FindMember(step);
            var target = member?.ReferenceEntityId is { } id ? registry.Find(id) : null;
            if (member is null || target is null) return null;
            hops.Add(new ZoneHop(current, member, target));
            current = target;
        }
        if (current.Id != d.ZoneEntityId || current.FindMember(d.ZoneMember) is not { TimeZone: true } zone) return null;
        return new BusinessZonePath(entity, hops, current, zone, d, null);
    }

    /// <summary>True when <paramref name="entity"/> is a tree whose <paramref name="member"/> is inherited from ancestors (nullable).</summary>
    public static bool Inherits(EntityDescriptor entity, MemberDescriptor member) => entity.Hierarchy is not null && member.IsNullable;
}
