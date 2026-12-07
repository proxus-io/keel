using System.Text.Json;
using Keel.Runtime.Live;

namespace Keel.Runtime.Tests;

/// <summary>The per-subscription coalescer of live telemetry: last / window frames, split-by field names, sequence numbers, late
/// samples, the field cap and gaps.</summary>
public sealed class TelemetryCoalescerTests
{
    private static JsonElement Parse(string? json) => JsonDocument.Parse(json ?? throw new InvalidOperationException("no frame")).RootElement.Clone();

    [Fact]
    public void LastMode_SendsTheLatestValuePerField_OnePointPerTick()
    {
        var c = new TelemetryCoalescer("k", TelemetryLiveMode.Last);
        Assert.Null(c.Flush());
        c.Add(1000, "Value|a", 1);
        c.Add(1500, "Value|a", 2);
        c.Add(1200, "Value|b", null);
        var frame = Parse(c.Flush());
        Assert.Equal("k", frame.GetProperty("key").GetString());
        Assert.Equal(1, frame.GetProperty("seq").GetInt64());
        Assert.Equal([1500L], frame.GetProperty("t").EnumerateArray().Select(t => t.GetInt64()));
        Assert.Equal(2, frame.GetProperty("values").GetProperty("Value|a")[0].GetDouble());
        Assert.Equal(JsonValueKind.Null, frame.GetProperty("values").GetProperty("Value|b")[0].ValueKind);
        Assert.Null(c.Flush());
        c.Add(2000, "Value|b", 5);
        var second = Parse(c.Flush());
        Assert.Equal(2, second.GetProperty("seq").GetInt64());
        Assert.Equal(["Value|b"], second.GetProperty("values").EnumerateObject().Select(p => p.Name)); // untouched fields are absent
    }

    [Fact]
    public void WindowMode_SendsMinMaxAndLast()
    {
        var c = new TelemetryCoalescer("w", TelemetryLiveMode.Window);
        foreach (var (t, v) in new[] { (1L, 5.0), (2L, -1.0), (3L, 9.0), (4L, 2.0) }) c.Add(t, "Value", v);
        c.Add(5, "Value", double.NaN); // not representable: null, never a min / max
        var values = Parse(c.Flush()).GetProperty("values");
        Assert.Equal(-1, values.GetProperty("Value.min")[0].GetDouble());
        Assert.Equal(9, values.GetProperty("Value.max")[0].GetDouble());
        Assert.Equal(JsonValueKind.Null, values.GetProperty("Value")[0].ValueKind);
    }

    [Fact]
    public void LateSamples_AreDropped_AndTheFieldCapHolds()
    {
        var c = new TelemetryCoalescer("k", TelemetryLiveMode.Last, maxFields: 2);
        Assert.True(c.Add(100, "a", 1));
        Assert.True(c.Add(100, "b", 1));
        Assert.False(c.Add(100, "c", 1));
        c.Flush();
        Assert.Equal(100, c.LastFlushed);
        Assert.False(c.Add(99, "a", 2)); // older than the last frame: history, not live
        Assert.True(c.Add(100, "a", 3));
        Assert.False(c.HasGap);
    }

    [Fact]
    public void Gaps_KeepTheEarliestStart_AndAreTakenOnce()
    {
        var c = new TelemetryCoalescer("k", TelemetryLiveMode.Last);
        Assert.Equal(77, c.GapStart(77));
        c.Add(500, "a", 1);
        c.Flush();
        Assert.Equal(500, c.GapStart(77));
        c.MarkGap(900);
        c.MarkGap(600);
        Assert.True(c.TakeGap(out var from));
        Assert.Equal(600, from);
        Assert.False(c.TakeGap(out _));
        Assert.Equal("""{"key":"k","from":600}""", TelemetryCoalescer.GapJson("k", 600));
    }
}
