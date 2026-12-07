using System.Text.Json;
using Keel.Runtime.Json;
using Keel.Runtime.Query;

namespace Keel.Runtime.Telemetry;

/// <summary>
/// The answer of an object series query, in the shape of an unsplit telemetry series (<see cref="SeriesResultWriter"/>) so trend charts
/// render it unchanged; value labels name the series (<c>Avg(Temperature)</c>):
/// <code>
/// {"bucket","bucketMs","calendar","timeZone","from","to","times":[ms,..],"splitBy":null,"truncated":false,
///  "series":[{"count":[n,..],"values":{"Avg(Temperature)":[v|null,..]}}],"rollups":[{"relation":"machines","objects":3,"truncated":false}]}
/// </code>
/// <c>count</c> is the largest row count of any source in a bucket (a bucket is a gap only when no series has a reading); a series without a
/// reading in a bucket is <c>null</c> there (never interpolated). <c>truncated</c> is true when a rollup reached its fan-out limit.
/// </summary>
public sealed class ObjectSeriesResult
{
    public sealed record RollupInfo(string Relation, int Objects, bool Truncated);

    private readonly BucketPlan _grid;
    private readonly IReadOnlyList<SeriesSpec> _outputs;
    private readonly long[] _counts;
    private readonly TypedValue?[][] _values;

    public ObjectSeriesResult(BucketPlan grid, IReadOnlyList<SeriesSpec> outputs)
    {
        _grid = grid;
        _outputs = outputs;
        _counts = new long[grid.Count];
        _values = [.. outputs.Select(_ => new TypedValue?[grid.Count])];
    }

    public List<RollupInfo> Rollups { get; } = [];

    public BucketPlan Grid => _grid;

    /// <summary>Value of output <paramref name="output"/> in bucket <paramref name="slot"/> (null: no reading).</summary>
    public TypedValue? Value(int output, int slot) => _values[output][slot];

    /// <summary>Copies spec <paramref name="spec"/> of a source result into output <paramref name="output"/> (gaps stay null).</summary>
    public void Set(int output, SeriesResultWriter rows, int spec)
    {
        var counts = rows.Counts;
        var values = rows.ValuesOf(spec);
        var n = Math.Min(Math.Min(counts.Length, values.Length), _counts.Length);
        for (var slot = 0; slot < n; slot++)
        {
            if (counts[slot] == 0) continue;
            _counts[slot] = Math.Max(_counts[slot], counts[slot]);
            _values[output][slot] = values[slot];
        }
    }

    public void Write(Utf8JsonWriter w)
    {
        w.WriteStartObject();
        w.WriteString("bucket", _grid.Bucket);
        w.WriteNumber("bucketMs", _grid.WidthMs);
        w.WriteBoolean("calendar", _grid.IsCalendar);
        w.WriteString("timeZone", _grid.Zone.Id);
        w.WriteString("from", _grid.From.UtcDateTime);
        w.WriteString("to", _grid.To.UtcDateTime);
        w.WriteStartArray("times");
        foreach (var t in _grid.Starts) w.WriteNumberValue(t);
        w.WriteEndArray();
        w.WriteNull("splitBy");
        w.WriteBoolean("truncated", Rollups.Exists(r => r.Truncated));
        w.WriteStartArray("series");
        w.WriteStartObject();
        w.WriteStartArray("count");
        foreach (var c in _counts) w.WriteNumberValue(c);
        w.WriteEndArray();
        w.WriteStartObject("values");
        for (var i = 0; i < _outputs.Count; i++)
        {
            w.WriteStartArray(_outputs[i].Label);
            foreach (var v in _values[i])
            {
                if (v is { IsNull: false } value) TypedValueJson.Write(w, value);
                else w.WriteNullValue();
            }
            w.WriteEndArray();
        }
        w.WriteEndObject();
        w.WriteEndObject();
        w.WriteEndArray();
        w.WriteStartArray("rollups");
        foreach (var r in Rollups)
        {
            w.WriteStartObject();
            w.WriteString("relation", r.Relation);
            w.WriteNumber("objects", r.Objects);
            w.WriteBoolean("truncated", r.Truncated);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }
}
