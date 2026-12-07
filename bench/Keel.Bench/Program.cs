using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Keel.Bench;

// Keel HTTP benchmark harness. Usage (bench/run-http.sh drives it for the JIT and the Native AOT host):
//   dotnet bench/Keel.Bench/bin/Release/net10.0/Keel.Bench.dll --base http://localhost:5091 --label jit --out results/jit.json
//     [--iterations 300] [--iterations-c16 800] [--warmup 50] [--concurrency 1,16] [--only <regex>]
//     [--tenant <guid>] [--signing-key <dev key>] [--issuer keel-dev] [--audience keel-api]
//     [--telemetry-end 2026-12-04T00:00:00Z] [--devices 2000]
// Callers: admin (Administrator) and sam (SalesRep: Read/Write only where OwnerId = currentUserId, Cost read-denied) for the
// product calls; admin for telemetry. Each call is verified once (status + content) before it is measured.
var options = Args.Parse(args);
var tenant = Guid.Parse(options.Get("tenant", "44444444-4444-4444-8444-444444444444"));
var key = options.Get("signing-key", "keel-local-development-signing-key-NOT-FOR-PRODUCTION");
var issuer = options.Get("issuer", "keel-dev");
var audience = options.Get("audience", "keel-api");
var iterations = int.Parse(options.Get("iterations", "300"), CultureInfo.InvariantCulture);
var iterationsC16 = int.Parse(options.Get("iterations-c16", "800"), CultureInfo.InvariantCulture);
var warmup = int.Parse(options.Get("warmup", "50"), CultureInfo.InvariantCulture);
var levels = options.Get("concurrency", "1,16").Split(',').Select(s => int.Parse(s, CultureInfo.InvariantCulture)).ToArray();
var only = options.Find("only") is { } pattern ? new Regex(pattern, RegexOptions.IgnoreCase) : null;
var telemetryEnd = DateTimeOffset.Parse(options.Get("telemetry-end", "2026-12-04T00:00:00Z"), CultureInfo.InvariantCulture);
var devices = int.Parse(options.Get("devices", "2000"), CultureInfo.InvariantCulture);
var label = options.Get("label", "host");
var baseUrl = new Uri(options.Get("base", "http://localhost:5080"));

using var http = new HttpClient(new SocketsHttpHandler
{
    MaxConnectionsPerServer = 256,
    PooledConnectionLifetime = Timeout.InfiniteTimeSpan,
    UseCookies = false,
    AutomaticDecompression = DecompressionMethods.None,
})
{ BaseAddress = baseUrl, Timeout = TimeSpan.FromSeconds(120) };

await WaitForHealthAsync(http);
var lifetime = TimeSpan.FromHours(6);
var admin = new Caller("admin", Guid.Parse("a0000000-0000-4000-8000-000000000001"),
    DevToken.Create(key, issuer, audience, Guid.Parse("a0000000-0000-4000-8000-000000000001"), tenant, "admin", ["Administrator"], lifetime));
var rep = new Caller("salesrep", Guid.Parse("a0000000-0000-4000-8000-000000000006"),
    DevToken.Create(key, issuer, audience, Guid.Parse("a0000000-0000-4000-8000-000000000006"), tenant, "sam", ["SalesRep"], lifetime));

var catalog = new Scenarios(http, tenant, telemetryEnd, devices);
var scenarios = new List<Scenario>();
scenarios.AddRange(await catalog.ProductScenariosAsync(admin, ownsCreated: true));
scenarios.AddRange(await catalog.ProductScenariosAsync(rep, ownsCreated: false));
scenarios.AddRange(catalog.TelemetryScenarios(admin));
if (only is not null) scenarios = [.. scenarios.Where(s => only.IsMatch(s.Caller.Key + "/" + s.Name))];

Console.WriteLine($"Keel bench '{label}' against {baseUrl}: {scenarios.Count} calls, concurrency {string.Join("/", levels)}, " +
                  $"warmup {warmup}, iterations {iterations} (c=1) / {iterationsC16} (c>1)");
var checks = new List<(string, string)>();
foreach (var s in scenarios)
{
    var check = await Runner.VerifyAsync(http, s, 900_000);
    checks.Add(($"{s.Caller.Key}/{s.Name}", check));
    Console.WriteLine($"  check {s.Caller.Key,-9} {s.Name,-32} {check}");
}

var results = new List<Result>();
var run = 0;
if (iterations > 0 || warmup > 0)
{
    Console.WriteLine($"| caller | call | c | n | err | p50 ms | p95 ms | p99 ms | max ms | req/s |");
    Console.WriteLine($"|---|---|--:|--:|--:|--:|--:|--:|--:|--:|");
}
foreach (var s in scenarios)
{
    foreach (var c in levels)
    {
        var n = c == 1 ? iterations : iterationsC16;
        var r = await Runner.MeasureAsync(http, s, c, Math.Max(warmup, warmup > 0 ? 2 * c : 0), n, ++run * 100_000);
        if (r.WarmupErrors > 0) Console.WriteLine($"    {r.WarmupErrors} warmup error(s): {r.FirstError}");
        if (n == 0) continue;
        results.Add(r);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"| {r.Caller} | {r.Scenario} | {c} | {r.Count} | {r.Errors + r.WarmupErrors} | {r.P50:F2} | {r.P95:F2} | {r.P99:F2} | {r.Max:F2} | {r.Throughput:F0} |"));
        if (r.FirstError is not null) Console.WriteLine($"    first error: {r.FirstError}");
    }
}

if (options.Find("out") is { } outPath)
{
    var meta = new Dictionary<string, string>
    {
        ["label"] = label,
        ["base"] = baseUrl.ToString(),
        ["startedUtc"] = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
        ["tenant"] = tenant.ToString("D"),
        ["warmup"] = warmup.ToString(CultureInfo.InvariantCulture),
        ["iterationsC1"] = iterations.ToString(CultureInfo.InvariantCulture),
        ["iterationsC16"] = iterationsC16.ToString(CultureInfo.InvariantCulture),
        ["client"] = $"{RuntimeInformation.FrameworkDescription} {RuntimeInformation.OSDescription} {RuntimeInformation.ProcessArchitecture}",
    };
    Runner.WriteJson(outPath, meta, checks, results);
    Console.WriteLine($"Wrote {outPath}");
}
return results.Any(r => r.Errors + r.WarmupErrors > 0) ? 1 : 0;

static async Task WaitForHealthAsync(HttpClient http)
{
    for (var i = 0; i < 300; i++)
    {
        try
        {
            using var r = await http.GetAsync("/health");
            if (r.IsSuccessStatusCode) return;
        }
        catch (HttpRequestException) { }
        await Task.Delay(100);
    }
    throw new InvalidOperationException("The host did not become healthy within 30 s.");
}

internal sealed class Args(Dictionary<string, string> values)
{
    public static Args Parse(string[] args)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal) || i + 1 >= args.Length)
                throw new ArgumentException($"Expected '--name value' pairs, got '{args[i]}'.");
            values[args[i][2..]] = args[++i];
        }
        return new Args(values);
    }

    public string? Find(string name) => values.GetValueOrDefault(name);

    public string Get(string name, string fallback) => values.GetValueOrDefault(name) ?? fallback;
}
