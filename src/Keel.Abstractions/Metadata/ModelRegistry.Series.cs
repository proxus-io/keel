namespace Keel.Metadata;

/// <summary>A bound series resolved against the composed model: its source telemetry entity and members.</summary>
public sealed record TimeSeriesSource(EntityDescriptor Entity, MemberDescriptor Value, MemberDescriptor Key, MemberDescriptor? TagMember);

/// <summary>
/// Time-series properties (<see cref="TimeSeriesAttribute"/>, <see cref="TimeSeriesRollupAttribute"/>) re-checked on the composed model —
/// the generator sees one assembly (KEEL057–KEEL059); here every source, member, relation and rolled-up series is resolved once.
/// </summary>
public sealed partial class ModelRegistry
{
    private readonly Dictionary<TimeSeriesDescriptor, TimeSeriesSource> _seriesSources = new(ReferenceEqualityComparer.Instance);

    /// <summary>The resolved source of a bound series (null for a rollup).</summary>
    public TimeSeriesSource? SourceOf(TimeSeriesDescriptor series) => _seriesSources.TryGetValue(series, out var s) ? s : null;

    /// <summary>
    /// The entity and series a rollup reads (<see cref="TimeSeriesRollupDescriptor.Series"/> of the end's target), or null for a bound
    /// series.
    /// </summary>
    public (RelationEnd End, EntityDescriptor Entity, TimeSeriesDescriptor Series)? RollupOf(EntityDescriptor owner, TimeSeriesDescriptor series)
    {
        if (series.Rollup is not { } rollup || FindRelationEnd(owner.Id, rollup.Relation) is not { } end) return null;
        var target = Get(end.ToEntityId);
        return target.FindSeries(rollup.Series) is { } inner ? (end, target, inner) : null;
    }

    /// <summary>The series' display unit: the declared one, else the source member's (rollups: the rolled-up series').</summary>
    public string? UnitOf(EntityDescriptor owner, TimeSeriesDescriptor series)
    {
        if (series.Unit is not null) return series.Unit;
        if (RollupOf(owner, series) is { } r) return UnitOf(r.Entity, r.Series);
        return SourceOf(series)?.Value.Unit;
    }

    /// <summary>The unit semantics of the source member (rollups: of the rolled-up series), or null.</summary>
    public QuantityDescriptor? QuantityOf(EntityDescriptor owner, TimeSeriesDescriptor series)
    {
        if (RollupOf(owner, series) is { } r) return QuantityOf(r.Entity, r.Series);
        return SourceOf(series)?.Value.Quantity;
    }

    private void ValidateSeries()
    {
        var errors = new List<string>();
        foreach (var e in Entities)
        {
            if (e.Series.Count == 0) continue;
            if (e.Kind != EntityKind.Entity)
            {
                errors.Add($"'{e.Id}': time series apply to [Entity] classes only.");
                continue;
            }
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var s in e.Series)
            {
                var at = $"Time series '{e.Id}.{s.Name}'";
                if (!names.Add(s.Name) || e.FindMember(s.Name) is not null || e.FindCollection(s.Name) is not null || e.FindCalculated(s.Name) is not null)
                    errors.Add($"{at}: the name is already used by a member, collection or series.");
                if (s.Rollup is { } rollup)
                {
                    if (FindRelationEnd(e.Id, rollup.Relation) is not { } end)
                        errors.Add($"{at}: '{rollup.Relation}' is not a relation end of '{e.Id}'.");
                    else if (Get(end.ToEntityId).FindSeries(rollup.Series) is not { } inner)
                        errors.Add($"{at}: '{end.ToEntityId}' has no time series '{rollup.Series}'.");
                    else if (inner.IsRollup)
                        errors.Add($"{at}: '{end.ToEntityId}.{rollup.Series}' is itself a rollup (rollups are one level).");
                    continue;
                }
                if (Resolve(s, at, errors) is { } source) _seriesSources[s] = source;
            }
        }
        if (errors.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
    }

    private TimeSeriesSource? Resolve(TimeSeriesDescriptor s, string at, List<string> errors)
    {
        if (s.SourceEntityId is not { } sourceId || Find(sourceId) is not { Kind: EntityKind.Telemetry } source)
        {
            errors.Add($"{at}: source '{s.SourceEntityId}' is not a [Telemetry] entity.");
            return null;
        }
        var value = s.ValueMember is { } v ? source.FindMember(v) : null;
        var key = s.KeyMember is { } k ? source.FindMember(k) : null;
        var tag = s.TagMember is { } t ? source.FindMember(t) : null;
        if (value is null || value.DataType is not (DataType.Int32 or DataType.Int64 or DataType.Decimal or DataType.Double))
            errors.Add($"{at}: '{sourceId}.{s.ValueMember}' is not a numeric member.");
        else if (key is null || key.DataType != DataType.Guid || key.Index == source.TimeIndex)
            errors.Add($"{at}: Key '{sourceId}.{s.KeyMember}' is not a Guid member.");
        else if ((s.TagMember is null) != (s.Tag is null))
            errors.Add($"{at}: TagMember and Tag must be set together.");
        else if (s.TagMember is not null && (tag is null || tag.DataType is not (DataType.String or DataType.Enum)))
            errors.Add($"{at}: TagMember '{sourceId}.{s.TagMember}' is not a string or enum member.");
        else if (tag is { DataType: DataType.Enum } && !tag.EnumValues.Any(x => x.Name == s.Tag))
            errors.Add($"{at}: Tag '{s.Tag}' is not a value of '{sourceId}.{s.TagMember}'.");
        else
            return new TimeSeriesSource(source, value, key, tag);
        return null;
    }
}
