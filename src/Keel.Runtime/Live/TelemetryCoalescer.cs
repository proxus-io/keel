using System.Buffers;
using System.Text;
using System.Text.Json;

namespace Keel.Runtime.Live;

/// <summary>How a live telemetry subscription coalesces the samples of one tick (<c>LiveSubscription.mode</c>).</summary>
public enum TelemetryLiveMode : byte
{
    /// <summary>The latest value per field (KPI, gauge, lamp).</summary>
    Last,
    /// <summary>Per field min / max / last of the tick (trends at high rate: spikes survive).</summary>
    Window,
}

/// <summary>
/// The per-subscription coalescer of live telemetry: samples (epoch ms, field, value) are folded per field until the next tick, then
/// <see cref="Flush"/> writes one client frame <c>{"key","seq","t":[ms],"values":{field:[v]}}</c> (window mode adds <c>field.min</c> /
/// <c>field.max</c>). One point per tick: <c>t</c> is the newest sample time of the tick; fields without a sample in the tick are absent
/// (the client keeps its last value). Samples older than the last flushed time are dropped (late or backfilled readings belong to
/// history, never to the live tail). <see cref="Seq"/> grows by one per frame. At most <see cref="MaxFields"/> distinct fields are tracked
/// (split-by keys included); further fields are ignored. Not thread-safe: one owner (the live telemetry loop) calls it.
/// </summary>
public sealed class TelemetryCoalescer(string key, TelemetryLiveMode mode, int maxFields = TelemetryCoalescer.DefaultMaxFields)
{
    public const int DefaultMaxFields = 200;

    private readonly Dictionary<string, Slot> _slots = new(StringComparer.Ordinal);
    private readonly List<string> _order = [];
    private long _newest = long.MinValue;
    private long _flushed = long.MinValue;
    private long _gapFrom = long.MaxValue;

    private struct Slot
    {
        public bool Has;
        public double? Last;
        public double Min, Max;
        public bool HasRange;
    }

    public string Key { get; } = key;
    public TelemetryLiveMode Mode { get; } = mode;
    public int MaxFields { get; } = maxFields;
    /// <summary>Sequence number of the last frame (0 before the first).</summary>
    public long Seq { get; private set; }
    /// <summary>Time (epoch ms) of the newest sample ever flushed; <see cref="long.MinValue"/> before the first frame.</summary>
    public long LastFlushed => _flushed;
    /// <summary>Are samples waiting for the next tick?</summary>
    public bool HasData => _newest != long.MinValue;
    /// <summary>Is a gap pending (<see cref="MarkGap"/>)?</summary>
    public bool HasGap => _gapFrom != long.MaxValue;

    /// <summary>Adds one sample; false when it was dropped (older than the last frame, or a field beyond <see cref="MaxFields"/>). In window
    /// mode a late sample still widens the next frame's min / max (a spike from a slower writer is kept), without becoming its last value.</summary>
    public bool Add(long time, string field, double? value)
    {
        var late = time < _flushed;
        if (late && (Mode != TelemetryLiveMode.Window || value is not { } lv || !double.IsFinite(lv))) return false;
        ref var slot = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(_slots, field, out var exists);
        if (!exists)
        {
            if (_slots.Count > MaxFields)
            {
                _slots.Remove(field);
                return false;
            }
            _order.Add(field);
        }
        var x = value is { } v && double.IsFinite(v) ? v : (double?)null;
        if (!late || !slot.Has)
        {
            slot.Last = late ? null : x;
            slot.Has = true;
        }
        if (x is { } r)
        {
            if (!slot.HasRange) { slot.Min = r; slot.Max = r; slot.HasRange = true; }
            else { if (r < slot.Min) slot.Min = r; if (r > slot.Max) slot.Max = r; }
        }
        // A frame of late samples only is stamped just after the last one, so frame times stay strictly increasing.
        var stamp = late ? _flushed + 1 : time;
        if (stamp > _newest) _newest = stamp;
        return true;
    }

    /// <summary>Asks the client to backfill from <paramref name="from"/> (epoch ms; the earliest pending gap wins). Pending samples are
    /// kept: they are newer than the gap.</summary>
    public void MarkGap(long from)
    {
        if (from < _gapFrom) _gapFrom = from;
    }

    /// <summary>Takes the pending gap (false when none): the client backfills from <paramref name="from"/> (epoch ms).</summary>
    public bool TakeGap(out long from)
    {
        from = _gapFrom;
        if (from == long.MaxValue) return false;
        _gapFrom = long.MaxValue;
        return true;
    }

    /// <summary>The time a gap should backfill from when frames are lost now: just after the last delivered frame, else
    /// <paramref name="fallback"/>.</summary>
    public long GapStart(long fallback) => _flushed == long.MinValue ? fallback : _flushed;

    /// <summary>The frame of the tick (and resets the tick), or null when no sample arrived.</summary>
    public string? Flush()
    {
        if (_newest == long.MinValue) return null;
        var buffer = new ArrayBufferWriter<byte>(128 + _order.Count * 32);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("key", Key);
            w.WriteNumber("seq", ++Seq);
            w.WriteStartArray("t");
            w.WriteNumberValue(_newest);
            w.WriteEndArray();
            w.WriteStartObject("values");
            foreach (var field in _order)
            {
                var slot = _slots[field];
                if (!slot.Has) continue;
                if (Mode == TelemetryLiveMode.Window)
                {
                    WriteOne(w, field + ".min", slot.HasRange ? slot.Min : null);
                    WriteOne(w, field + ".max", slot.HasRange ? slot.Max : null);
                }
                WriteOne(w, field, slot.Last);
            }
            w.WriteEndObject();
            w.WriteEndObject();
        }
        _flushed = _newest;
        _newest = long.MinValue;
        foreach (var field in _order) _slots[field] = default;
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void WriteOne(Utf8JsonWriter w, string name, double? value)
    {
        w.WriteStartArray(name);
        if (value is { } v) w.WriteNumberValue(v);
        else w.WriteNullValue();
        w.WriteEndArray();
    }

    /// <summary><c>{"key":…,"from":ms}</c>.</summary>
    public static string GapJson(string key, long from)
    {
        var buffer = new ArrayBufferWriter<byte>(64);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("key", key);
            w.WriteNumber("from", from);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
