using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Keel.Bench;

/// <summary>Latency summary of one scenario at one concurrency (milliseconds, client-side, full response body read).
/// <see cref="WarmupErrors"/> counts unexpected statuses during the (discarded) warmup: they are failures too.</summary>
internal sealed record Result(string Scenario, string Caller, int Concurrency, int Count, int Errors, int WarmupErrors, double P50,
    double P95, double P99, double Max, double Mean, double Throughput, string? FirstError);

internal static class Runner
{
    /// <summary>Warmup (discarded), then <paramref name="iterations"/> requests spread over <paramref name="concurrency"/> workers.</summary>
    public static async Task<Result> MeasureAsync(HttpClient http, Scenario s, int concurrency, int warmup, int iterations, int offset)
    {
        var (warmupErrors, warmupFirst) = warmup > 0 ? await RunAsync(http, s, concurrency, warmup, offset, null) : (0, null);
        var latencies = new double[iterations];
        var watch = Stopwatch.StartNew();
        var (errors, firstError) = await RunAsync(http, s, concurrency, iterations, offset + warmup, latencies);
        var wall = watch.Elapsed.TotalSeconds;
        Array.Sort(latencies);
        return new Result(s.Name, s.Caller.Key, concurrency, iterations, errors, warmupErrors, Percentile(latencies, 0.50), Percentile(latencies, 0.95),
            Percentile(latencies, 0.99), latencies.Length > 0 ? latencies[^1] : 0, latencies.Length > 0 ? latencies.Average() : 0,
            iterations / wall, firstError ?? (warmupFirst is null ? null : "warmup: " + warmupFirst));
    }

    private static async Task<(int Errors, string? First)> RunAsync(HttpClient http, Scenario s, int concurrency, int count, int offset,
        double[]? latencies)
    {
        var next = -1;
        var errors = 0;
        string? first = null;
        var workers = Enumerable.Range(0, Math.Min(concurrency, Math.Max(count, 1))).Select(_ => Task.Run(async () =>
        {
            int i;
            while ((i = Interlocked.Increment(ref next)) < count)
            {
                using var request = s.Build(offset + i);
                var start = Stopwatch.GetTimestamp();
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
                await response.Content.CopyToAsync(Stream.Null);
                if (latencies is not null) latencies[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if ((int)response.StatusCode != s.Expected && Interlocked.Increment(ref errors) == 1)
                    first = $"{(int)response.StatusCode} for {request.Method} {request.RequestUri}";
            }
        })).ToArray();
        await Task.WhenAll(workers);
        return (errors, first);
    }

    /// <summary>Nearest-rank percentile of sorted values.</summary>
    public static double Percentile(double[] sorted, double q) =>
        sorted.Length == 0 ? 0 : sorted[Math.Clamp((int)Math.Ceiling(q * sorted.Length) - 1, 0, sorted.Length - 1)];

    /// <summary>One request, checked for status and plausible content; returns a one-line description for the report.</summary>
    public static async Task<string> VerifyAsync(HttpClient http, Scenario s, int offset)
    {
        using var request = s.Build(offset);
        using var response = await http.SendAsync(request);
        var body = await response.Content.ReadAsByteArrayAsync();
        if ((int)response.StatusCode != s.Expected)
            throw new InvalidOperationException($"{s.Caller.Key}/{s.Name}: expected {s.Expected}, got {(int)response.StatusCode}: " +
                Encoding.UTF8.GetString(body.AsSpan(0, Math.Min(body.Length, 300))));
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        var owner = s.Caller.User.ToString("D");
        if (root.TryGetProperty("rows", out var rows))
        {
            var n = rows.GetArrayLength();
            var foreign = rows.EnumerateArray().Count(r => r.TryGetProperty("OwnerId", out var o) && o.GetString() != owner);
            var cost = rows.EnumerateArray().Count(r => r.TryGetProperty("Cost", out _));
            return $"{n} rows, next={(root.GetProperty("next").ValueKind == JsonValueKind.String ? "cursor" : "null")}, " +
                   $"rows owned by others={foreign}, rows with Cost={cost}";
        }
        if (root.TryGetProperty("groups", out var groups))
        {
            var parts = groups.EnumerateArray().Select(g =>
                $"{(g.TryGetProperty("key", out var k) ? k.ToString() : "total")}:{g.GetProperty("count").GetInt64()}");
            return $"{groups.GetArrayLength()} groups ({string.Join(", ", parts)})";
        }
        if (root.TryGetProperty("items", out var items)) return $"{items.GetArrayLength()} lookup items";
        return root.TryGetProperty("Id", out var id)
            ? $"object {id.GetString()}, owner {(root.TryGetProperty("OwnerId", out var o2) ? o2.GetString() == owner ? "self" : "other" : "n/a")}, " +
              $"Cost {(root.TryGetProperty("Cost", out _) ? "present" : "absent")}"
            : "ok";
    }

    public static void WriteJson(string path, IReadOnlyDictionary<string, string> meta, IReadOnlyList<(string Key, string Check)> checks,
        IReadOnlyList<Result> results)
    {
        using var stream = File.Create(path);
        using var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
        w.WriteStartObject();
        foreach (var (k, v) in meta) w.WriteString(k, v);
        w.WriteStartObject("checks");
        foreach (var (k, v) in checks) w.WriteString(k, v);
        w.WriteEndObject();
        w.WriteStartArray("results");
        foreach (var r in results)
        {
            w.WriteStartObject();
            w.WriteString("scenario", r.Scenario);
            w.WriteString("caller", r.Caller);
            w.WriteNumber("concurrency", r.Concurrency);
            w.WriteNumber("count", r.Count);
            w.WriteNumber("errors", r.Errors);
            w.WriteNumber("warmupErrors", r.WarmupErrors);
            w.WriteNumber("p50", Math.Round(r.P50, 2));
            w.WriteNumber("p95", Math.Round(r.P95, 2));
            w.WriteNumber("p99", Math.Round(r.P99, 2));
            w.WriteNumber("max", Math.Round(r.Max, 2));
            w.WriteNumber("mean", Math.Round(r.Mean, 2));
            w.WriteNumber("rps", Math.Round(r.Throughput, 1));
            if (r.FirstError is not null) w.WriteString("firstError", r.FirstError);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }
}
