using Keel.Criteria;
using Keel.Metadata;
using Keel.Runtime.Security;

namespace Keel.Runtime.Telemetry;

/// <summary>The related objects of a rollup (graph engine, caller's permissions) and whether more exist than were returned.</summary>
public delegate Task<(IReadOnlyList<Guid> Ids, bool Truncated)> RollupReader(RelationEnd end, Guid id, CancellationToken cancellationToken);

/// <summary>Runs one series request against a telemetry source with the caller's permissions (ClickHouse, statement timeout).</summary>
public delegate Task<SeriesResultWriter> SeriesRunner(EntityDescriptor source, SeriesRequest request, CancellationToken cancellationToken);

/// <summary>
/// The time series of one object (<c>POST /api/data/{entity}/{id}/series/query</c>): a <see cref="SeriesRequest"/> whose fields are series
/// names, answered in the shape of a telemetry series without split (<see cref="ObjectSeriesResult"/>). Every requested series is checked
/// by <see cref="SeriesAccess"/> (unknown and unreadable are the same 400); series sharing a source, key and tag are read by one statement
/// on the existing telemetry series compiler with the filter <c>key = id [AND tag = ..]</c> (rollups: <c>key IN (related ids)</c>), so the
/// tenant, the source's read predicate and the range / bucket limits apply exactly as for trend charts. The caller checks that the object
/// is readable first.
/// </summary>
public sealed class ObjectSeriesQuery(ModelRegistry registry, EffectivePermissions permissions, TimeSpan maxRange)
{
    /// <summary>Series of a request with the same source, key and tag (rollups: the same relation end as well).</summary>
    private sealed record GroupKey(string Source, string Key, string? TagMember, string? Tag, string? RollupEnd);

    private sealed class Group(TimeSeriesSource source, TimeSeriesDescriptor series, RelationEnd? end)
    {
        public TimeSeriesSource Source { get; } = source;
        public TimeSeriesDescriptor Series { get; } = series;
        public RelationEnd? End { get; } = end;
        public List<SeriesSpec> Specs { get; } = [];
        /// <summary>Per output spec: its index in <see cref="Specs"/>.</summary>
        public List<(int Output, int Spec)> Outputs { get; } = [];
    }

    public async Task<ObjectSeriesResult> RunAsync(EntityDescriptor entity, Guid id, SeriesRequest request, RollupReader related,
        SeriesRunner run, CancellationToken cancellationToken)
    {
        if (request.SplitBy is not null || request.Filter is not null)
            throw new KeelQueryException("Object series take no 'splitBy' or 'filter': the object is the filter.");
        if (request.From is not { } from || request.To is not { } to) throw new KeelQueryException("Series queries require 'from' and 'to'.");
        if (to <= from) throw new KeelQueryException("'to' must be later than 'from'.");
        if (to - from > maxRange) throw new KeelQueryException($"The time range exceeds the maximum of {maxRange.TotalDays:0.##} days.");
        if (request.Series.Count == 0) throw new KeelQueryException("'series' must name at least one series.");
        var zone = Export.ExportValues.FindZone(request.TimeZone) ?? throw new KeelQueryException("Unknown time zone in 'timeZone'.");
        var bucket = request.Bucket is null or "auto" ? SeriesBuckets.Auto(to - from, request.Points) : request.Bucket;
        if (SeriesBuckets.IsBusiness(bucket) ? request.Clock is null : SeriesBuckets.Seconds(bucket) is null)
            throw new KeelQueryException($"Unknown bucket '{(bucket.Length > 16 ? bucket[..16] : bucket)}'.");
        var grid = BucketPlan.For(request, bucket, from, to, zone);

        var outputs = new List<SeriesSpec>();
        var groups = new Dictionary<GroupKey, Group>();
        foreach (var spec in request.Series)
        {
            var series = SeriesAccess.Require(registry, permissions, entity, spec.Field);
            if (outputs.Exists(o => o.Label == spec.Label)) continue;
            RelationEnd? end = null;
            var bound = series;
            if (series.IsRollup)
            {
                var r = registry.RollupOf(entity, series)!.Value;
                (end, bound) = (r.End, r.Series);
            }
            var source = registry.SourceOf(bound)!;
            var key = new GroupKey(source.Entity.Id, source.Key.Name, source.TagMember?.Name, bound.Tag, end?.Name);
            if (!groups.TryGetValue(key, out var group)) groups[key] = group = new Group(source, bound, end);
            var inner = new SeriesSpec(source.Value.Name, spec.Function);
            var at = group.Specs.FindIndex(s => s.Label == inner.Label);
            if (at < 0)
            {
                at = group.Specs.Count;
                group.Specs.Add(inner);
            }
            group.Outputs.Add((outputs.Count, at));
            outputs.Add(spec);
        }

        var result = new ObjectSeriesResult(grid, outputs);
        foreach (var group in groups.Values)
        {
            IReadOnlyList<Guid> ids = [id];
            if (group.End is { } end)
            {
                var (children, truncated) = await related(end, id, cancellationToken);
                ids = children;
                result.Rollups.Add(new ObjectSeriesResult.RollupInfo(end.Name, children.Count, truncated));
                if (children.Count == 0) continue;
            }
            var filter = KeyFilter(group.Source, ids, group.Series.Tag);
            var inner = new SeriesRequest
            {
                From = from, To = to, Bucket = bucket, Points = request.Points, Series = group.Specs, Filter = filter, TimeZone = request.TimeZone, WeekStart = request.WeekStart,
                ZoneMode = request.ZoneMode, Clock = request.Clock,
            };
            var rows = await run(group.Source.Entity, inner, cancellationToken);
            foreach (var (output, spec) in group.Outputs) result.Set(output, rows, spec);
        }
        return result;
    }

    /// <summary><c>key = id</c> (or <c>key IN (..)</c>) and, for a tagged series, <c>tag = Tag</c>, as criteria over the source.</summary>
    public static CriteriaNode KeyFilter(TimeSeriesSource source, IReadOnlyList<Guid> ids, string? tag)
    {
        var key = ids.Count == 1
            ? Crit.Eq(source.Key.Name, Operand.Of(ids[0]))
            : Crit.In(source.Key.Name, [.. ids.Select(Operand.Of)]);
        return source.TagMember is { } t && tag is not null ? Crit.And(key, Crit.Eq(t.Name, Operand.Of(tag))) : key;
    }
}
