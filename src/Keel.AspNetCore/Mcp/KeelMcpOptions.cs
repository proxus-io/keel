using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace Keel.AspNetCore.Mcp;

/// <summary>
/// The Model Context Protocol server (<c>Keel:Mcp:*</c>), mapped by <c>MapKeel</c> at <see cref="Path"/> when <see cref="Enabled"/>:
/// <list type="bullet">
/// <item><c>Enabled</c> (false) — serve MCP (Streamable HTTP, POST JSON-RPC) with the same bearer authentication as the REST API.</item>
/// <item><c>AllowWrites</c> (false) — list and accept <c>keel_create</c> / <c>keel_update</c> / <c>keel_delete</c> / <c>keel_run_action</c>.</item>
/// <item><c>Path</c> (<c>/mcp</c>).</item>
/// <item><c>MaxRows</c> (200, 1..1000) — row cap of <c>keel_query</c> / <c>keel_aggregate</c> per call (larger <c>take</c> is clamped).</item>
/// <item><c>MaxResponseBytes</c> (262144, 16 KiB..4 MiB) — a larger tool result is truncated (rows dropped, a note added).</item>
/// <item><c>MaxRequestBytes</c> (1048576, 4 KiB..16 MiB) — larger messages are 413.</item>
/// <item><c>CallTimeoutSeconds</c> (30, 1..600) — a tool call running longer is cancelled (503 <c>timeout</c> as tool error); each SQL
/// statement is additionally bound by <c>Keel:Database:StatementTimeout</c>.</item>
/// <item><c>RateLimit:PermitsPerMinute</c> (120; 0 = off) and <c>RateLimit:Burst</c> (30) — per-user token bucket of this node ⇒ 429.</item>
/// <item><c>AllowedOrigins</c> (none) — browser origins allowed besides the server's own; a request with any other <c>Origin</c> is 403
/// (DNS-rebinding protection). Requests without <c>Origin</c> (desktop / CLI clients) are allowed.</item>
/// </list>
/// </summary>
public sealed class KeelMcpOptions
{
    public bool Enabled { get; set; }
    public bool AllowWrites { get; set; }
    public string Path { get; set; } = "/mcp";
    public int MaxRows { get; set; } = 200;
    public int MaxResponseBytes { get; set; } = 256 * 1024;
    public int MaxRequestBytes { get; set; } = 1024 * 1024;
    public TimeSpan CallTimeout { get; set; } = TimeSpan.FromSeconds(30);
    public int PermitsPerMinute { get; set; } = 120;
    public int Burst { get; set; } = 30;
    public IList<string> AllowedOrigins { get; } = [];

    public KeelMcpOptions ReadFrom(IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(section);
        int Int(string key, int value, int min, int max) =>
            section[key] is { Length: > 0 } s ? (int)Math.Clamp(long.Parse(s, CultureInfo.InvariantCulture), min, max) : value;
        if (section["Enabled"] is { Length: > 0 } enabled) Enabled = bool.Parse(enabled);
        if (section["AllowWrites"] is { Length: > 0 } writes) AllowWrites = bool.Parse(writes);
        if (section["Path"] is { Length: > 0 } path)
        {
            if (path[0] != '/' || path.Length > 100 || path.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '/' or '-' or '_' or '.')))
                throw new InvalidOperationException("Keel:Mcp:Path must be an absolute URL path such as /mcp.");
            Path = path;
        }
        MaxRows = Int("MaxRows", MaxRows, 1, Keel.Runtime.Sql.SqlCompilerOptions.MaxTake);
        MaxResponseBytes = Int("MaxResponseBytes", MaxResponseBytes, 16 * 1024, 4 * 1024 * 1024);
        MaxRequestBytes = Int("MaxRequestBytes", MaxRequestBytes, 4 * 1024, 16 * 1024 * 1024);
        CallTimeout = TimeSpan.FromSeconds(Int("CallTimeoutSeconds", (int)CallTimeout.TotalSeconds, 1, 600));
        PermitsPerMinute = Int("RateLimit:PermitsPerMinute", PermitsPerMinute, 0, 100_000);
        Burst = Int("RateLimit:Burst", Burst, 1, 100_000);
        foreach (var origin in section.GetSection("AllowedOrigins").GetChildren().Select(c => c.Value).OfType<string>())
        {
            if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                throw new InvalidOperationException($"Keel:Mcp:AllowedOrigins: '{origin}' is not an http(s) origin.");
            AllowedOrigins.Add(uri.GetLeftPart(UriPartial.Authority));
        }
        return this;
    }
}

/// <summary>
/// Per-user token buckets of this node (<see cref="KeelMcpOptions.PermitsPerMinute"/>, <see cref="KeelMcpOptions.Burst"/>): each MCP
/// request takes one token; an empty bucket answers 429 with the seconds until the next token. Bounded (cleared above 100k users).
/// </summary>
public sealed class McpRateLimiter(TimeProvider time)
{
    private const int MaxEntries = 100_000;
    private sealed class Bucket { public double Tokens; public long Stamp; }
    private readonly ConcurrentDictionary<(Guid Tenant, Guid User), Bucket> _buckets = new();

    /// <summary>Takes a token; false with the wait until the next one when the bucket is empty.</summary>
    public bool TryTake(Guid tenant, Guid user, KeelMcpOptions options, out TimeSpan retryAfter) =>
        TryTake(tenant, user, options.PermitsPerMinute, options.Burst, out retryAfter);

    /// <summary>Takes a token from a bucket refilled at <paramref name="permitsPerMinute"/> (0 = unlimited) holding at most <paramref name="burst"/>.</summary>
    public bool TryTake(Guid tenant, Guid user, int permitsPerMinute, int burst, out TimeSpan retryAfter)
    {
        retryAfter = TimeSpan.Zero;
        if (permitsPerMinute <= 0) return true;
        if (_buckets.Count >= MaxEntries) _buckets.Clear();
        var now = time.GetTimestamp();
        var bucket = _buckets.GetOrAdd((tenant, user), _ => new Bucket { Tokens = burst, Stamp = now });
        var perSecond = permitsPerMinute / 60.0;
        lock (bucket)
        {
            bucket.Tokens = Math.Min(burst, bucket.Tokens + time.GetElapsedTime(bucket.Stamp, now).TotalSeconds * perSecond);
            bucket.Stamp = now;
            if (bucket.Tokens >= 1)
            {
                bucket.Tokens -= 1;
                return true;
            }
            retryAfter = TimeSpan.FromSeconds(Math.Ceiling((1 - bucket.Tokens) / perSecond));
            return false;
        }
    }
}
