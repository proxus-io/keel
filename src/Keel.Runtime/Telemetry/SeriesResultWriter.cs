using System.Text.Json;
using Keel.Runtime.Json;
using Keel.Runtime.Query;
using Keel.Runtime.Sql;

namespace Keel.Runtime.Telemetry;

/// <summary>
/// Collects the rows of <see cref="SqlCompiler.BuildSeries"/> into dense per-series arrays over the bucket grid and writes
/// <code>
/// {"bucket":"1h","bucketMs":3600000,"calendar":false,"timeZone":"Europe/Istanbul","from":"..Z","to":"..Z","times":[ms,..],
///  "splitBy":"MachineId"|null,"truncated":false,
///  "series":[{"key":..,"other":false,"count":[n,..],"values":{"Avg(Temperature)":[v|null,..]}}]}
/// </code>
/// Every array has one entry per bucket. A bucket without rows is a gap: count 0 and <c>null</c> values (never interpolated). Series follow
/// the key order (most rows first); the "others" series (<c>"other":true</c>, key null) comes last. Without a split there is one series
/// without <c>key</c>/<c>other</c>.
/// </summary>
public sealed partial class SeriesResultWriter
{
    private readonly SeriesPlan _plan;
    private readonly List<Series> _series = [];
    private readonly bool _split;

    private sealed class Series(TypedValue key, bool other, int buckets, int specs)
    {
        public TypedValue Key { get; } = key;
        public bool Other { get; } = other;
        public long[] Counts { get; } = new long[buckets];
        public TypedValue?[][] Values { get; } = [.. Enumerable.Range(0, specs).Select(_ => new TypedValue?[buckets])];
    }

    /// <param name="keys">The split keys in display order (ignored without a split member).</param>
    public SeriesResultWriter(SeriesPlan plan, IReadOnlyList<TypedValue>? keys = null, bool truncated = false)
    {
        _plan = plan;
        _split = plan.Split is not null;
        Truncated = truncated;
        if (!_split) _series.Add(new Series(default, false, plan.Buckets.Count, plan.Series.Count));
        else foreach (var k in keys ?? []) _series.Add(new Series(k, false, plan.Buckets.Count, plan.Series.Count));
    }

    /// <summary>More split keys exist than were returned (their rows are in the "others" series).</summary>
    public bool Truncated { get; private set; }

    /// <summary>Rows read so far.</summary>
    public int Rows { get; private set; }

    /// <summary>Adds one row of the series statement (columns: slot[, other, key], count, aggregates). Rows outside the grid are ignored.</summary>
    public void Add(ReadOnlySpan<TypedValue> row)
    {
        Rows++;
        var slot = row[0].AsInt64;
        if (slot < 0 || slot >= _plan.Buckets.Count) return;
        var at = 1;
        Series target;
        if (_split)
        {
            var other = row[1].AsBoolean;
            var key = row[2];
            at = 3;
            target = other ? OthersSeries() : FindOrAdd(key);
        }
        else target = _series[0];
        target.Counts[slot] += row[at].AsInt64;
        for (var i = 0; i < _plan.Series.Count; i++)
            target.Values[i][slot] = row[at + 1 + i];
    }

    private Series OthersSeries()
    {
        if (_series.Count > 0 && _series[^1].Other) return _series[^1];
        Truncated = true;
        var others = new Series(default, true, _plan.Buckets.Count, _plan.Series.Count);
        _series.Add(others);
        return others;
    }

    private Series FindOrAdd(TypedValue key)
    {
        foreach (var s in _series)
            if (!s.Other && Same(s.Key, key)) return s;
        var series = new Series(key, false, _plan.Buckets.Count, _plan.Series.Count);
        var others = _series.Count > 0 && _series[^1].Other;
        _series.Insert(others ? _series.Count - 1 : _series.Count, series);
        return series;
    }

    private static bool Same(TypedValue a, TypedValue b) =>
        a.IsNull == b.IsNull && (a.IsNull || Equals(a.ToObject(), b.ToObject()));

    public void Write(Utf8JsonWriter w)
    {
        var buckets = _plan.Buckets;
        w.WriteStartObject();
        w.WriteString("bucket", buckets.Bucket);
        w.WriteNumber("bucketMs", buckets.WidthMs);
        w.WriteBoolean("calendar", buckets.IsCalendar);
        w.WriteString("timeZone", buckets.Zone.Id);
        w.WriteString("from", buckets.From.UtcDateTime);
        w.WriteString("to", buckets.To.UtcDateTime);
        w.WriteStartArray("times");
        foreach (var t in buckets.Starts) w.WriteNumberValue(t);
        w.WriteEndArray();
        if (_plan.Split is { } split) w.WriteString("splitBy", split.Path); else w.WriteNull("splitBy");
        w.WriteBoolean("truncated", Truncated);
        w.WriteStartArray("series");
        foreach (var s in _series)
        {
            w.WriteStartObject();
            if (_split)
            {
                w.WritePropertyName("key");
                TypedValueJson.Write(w, s.Key);
                w.WriteBoolean("other", s.Other);
            }
            w.WriteStartArray("count");
            foreach (var c in s.Counts) w.WriteNumberValue(c);
            w.WriteEndArray();
            w.WriteStartObject("values");
            for (var i = 0; i < _plan.Series.Count; i++)
            {
                w.WriteStartArray(_plan.Series[i].Spec.Label);
                for (var slot = 0; slot < buckets.Count; slot++)
                {
                    // A bucket without rows is a gap (null), whatever the aggregate would return for no input.
                    if (s.Counts[slot] == 0 || s.Values[i][slot] is not { } v) w.WriteNullValue();
                    else TypedValueJson.Write(w, v);
                }
                w.WriteEndArray();
            }
            w.WriteEndObject();
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }
}
