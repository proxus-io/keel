using System.Text.Json;
using Keel.Metadata;
using Keel.Runtime.Json;
using Keel.Runtime.Query;
using Keel.Runtime.Security;
using Keel.Runtime.Sql;

namespace Keel.Runtime.Telemetry;

/// <summary>Reads the rows of a compiled statement (ClickHouse, caller's tenant, statement timeout).</summary>
public delegate Task<List<TypedValue[]>> SeriesRowReader(SqlCommandSpec spec, CancellationToken cancellationToken);

/// <summary>
/// The newest reading of bound series for many objects (<c>POST /api/series/latest</c>, graph badges, list columns, MCP): one
/// <see cref="SqlCompiler.BuildLatest"/> statement per source, key and tag over the readable ids, looking back <c>within</c> (a trend range
/// preset). Rollups have no latest value (they are bucket aggregates); naming one is a 400. The caller passes only ids it may read.
/// </summary>
public sealed class LatestSeriesQuery(ModelRegistry registry, EffectivePermissions permissions, SqlCompiler compiler, CriteriaContext context)
{
    public const int MaxIds = 200;

    private sealed record GroupKey(string Source, string Key, string? TagMember, string? Tag);

    /// <summary>The series to read: the named ones (each readable, else 400) or every readable bound series.</summary>
    public IReadOnlyList<TimeSeriesDescriptor> Select(EntityDescriptor entity, IReadOnlyList<string>? names)
    {
        if (names is null) return [.. SeriesAccess.Readable(registry, permissions, entity).Where(s => !s.IsRollup)];
        var list = new List<TimeSeriesDescriptor>();
        foreach (var name in names)
        {
            var s = SeriesAccess.Require(registry, permissions, entity, name);
            if (s.IsRollup) throw new KeelQueryException($"Series '{s.Name}' is a rollup: latest values exist for bound series only.");
            if (!list.Contains(s)) list.Add(s);
        }
        return list;
    }

    public async Task<LatestSeriesResult> RunAsync(IReadOnlyList<Guid> ids, IReadOnlyList<TimeSeriesDescriptor> series, DateTimeOffset from,
        DateTimeOffset to, SeriesRowReader read, CancellationToken cancellationToken)
    {
        var result = new LatestSeriesResult(ids, series);
        if (ids.Count == 0 || series.Count == 0) return result;
        var groups = new Dictionary<GroupKey, List<(int Index, TimeSeriesSource Source)>>();
        for (var i = 0; i < series.Count; i++)
        {
            var source = registry.SourceOf(series[i])!;
            var key = new GroupKey(source.Entity.Id, source.Key.Name, source.TagMember?.Name, series[i].Tag);
            if (!groups.TryGetValue(key, out var list)) groups[key] = list = [];
            list.Add((i, source));
        }
        foreach (var (key, members) in groups)
        {
            var source = members[0].Source;
            var values = members.Select(m => m.Source.Value.Name).Distinct(StringComparer.Ordinal).ToList();
            var filter = key.Tag is not null && source.TagMember is { } tag ? Keel.Criteria.Crit.Eq(tag.Name, Keel.Criteria.Operand.Of(key.Tag)) : null;
            var spec = compiler.BuildLatest(source.Entity, permissions.For(source.Entity), context, source.Key.Name, ids, values, filter, from, to);
            foreach (var row in await read(spec, cancellationToken))
            {
                if (row[0].IsNull || row[1].IsNull) continue;
                var id = row[0].AsGuid;
                foreach (var (index, s) in members)
                    result.Set(id, index, row[2 + values.IndexOf(s.Value.Name)], row[1]);
            }
        }
        return result;
    }
}

/// <summary>
/// <code>{"items":[{"id":"..","values":{"Temperature":{"value":21.5,"time":"..Z"}|null}}]}</code> — one item per readable id in request
/// order; a series without a reading in the window is <c>null</c>.
/// </summary>
public sealed class LatestSeriesResult(IReadOnlyList<Guid> ids, IReadOnlyList<TimeSeriesDescriptor> series)
{
    private readonly Dictionary<Guid, (TypedValue Value, TypedValue Time)?[]> _values = [];

    public IReadOnlyList<TimeSeriesDescriptor> Series => series;

    public void Set(Guid id, int series, TypedValue value, TypedValue time)
    {
        if (!_values.TryGetValue(id, out var row)) _values[id] = row = new (TypedValue, TypedValue)?[ids.Count == 0 ? 0 : Series.Count];
        row[series] = (value, time);
    }

    /// <summary>The newest value of series <paramref name="series"/> for <paramref name="id"/>, or null.</summary>
    public (TypedValue Value, TypedValue Time)? Get(Guid id, int series) =>
        _values.TryGetValue(id, out var row) ? row[series] : null;

    public void Write(Utf8JsonWriter w)
    {
        w.WriteStartObject();
        w.WriteStartArray("items");
        foreach (var id in ids)
        {
            w.WriteStartObject();
            w.WriteString("id", id);
            w.WriteStartObject("values");
            for (var i = 0; i < series.Count; i++)
            {
                w.WritePropertyName(series[i].Name);
                if (Get(id, i) is not { } v || v.Value.IsNull)
                {
                    w.WriteNullValue();
                    continue;
                }
                w.WriteStartObject();
                w.WritePropertyName("value");
                TypedValueJson.Write(w, v.Value);
                w.WritePropertyName("time");
                TypedValueJson.Write(w, v.Time);
                w.WriteEndObject();
            }
            w.WriteEndObject();
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }
}
