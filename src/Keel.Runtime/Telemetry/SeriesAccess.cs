using Keel.Metadata;
using Keel.Runtime.Graph;
using Keel.Runtime.Security;

namespace Keel.Runtime.Telemetry;

/// <summary>
/// Who may read a time-series property (the same rule for <c>/api/meta</c>, the series endpoints, the detail panel and MCP). A series is
/// readable when
/// <list type="number">
/// <item>the object side allows it: the entity is readable and the series is not denied like a member
/// (<see cref="EntityPermissions.CanReadSeries(TimeSeriesDescriptor)"/>);</item>
/// <item>the source side allows it: the source telemetry type is readable with its key, time, value and tag members (its object rules
/// filter the readings in SQL, like every telemetry query);</item>
/// <item>for a rollup, the relation end is traversable (<see cref="GraphRules.CanTraverse"/>) and the rolled-up series is readable.</item>
/// </list>
/// Whether the object itself is readable is checked per request (row level).
/// </summary>
public static class SeriesAccess
{
    public static bool CanRead(ModelRegistry registry, EffectivePermissions permissions, EntityDescriptor entity, TimeSeriesDescriptor series)
    {
        if (!permissions.For(entity).CanReadSeries(series)) return false;
        if (series.IsRollup)
            return registry.RollupOf(entity, series) is { } r && GraphRules.CanTraverse(permissions, r.End)
                && CanRead(registry, permissions, r.Entity, r.Series);
        if (registry.SourceOf(series) is not { } source) return false;
        var p = permissions.For(source.Entity);
        return p.CanRead && p.CanReadMember(source.Value.Index) && p.CanReadMember(source.Key.Index)
            && p.CanReadMember(source.Entity.TimeIndex) && (source.TagMember is null || p.CanReadMember(source.TagMember.Index));
    }

    /// <summary>The caller's readable series of <paramref name="entity"/>, in declaration order.</summary>
    public static IEnumerable<TimeSeriesDescriptor> Readable(ModelRegistry registry, EffectivePermissions permissions, EntityDescriptor entity) =>
        entity.Series.Where(s => CanRead(registry, permissions, entity, s));

    /// <summary>
    /// The readable series named <paramref name="name"/>; an unknown and an unreadable name are the same 400 (like members of a grouped
    /// query), so a denied series cannot be told from a missing one.
    /// </summary>
    public static TimeSeriesDescriptor Require(ModelRegistry registry, EffectivePermissions permissions, EntityDescriptor entity, string name) =>
        entity.FindSeries(name) is { } s && CanRead(registry, permissions, entity, s)
            ? s
            : throw new KeelQueryException($"Unknown series '{(name.Length > 64 ? name[..64] : name)}'.");
}
