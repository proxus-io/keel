using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace Keel.AspNetCore.Bulk;

/// <summary>
/// Bulk edit / delete of list selections (<c>Keel:Bulk:*</c>): <c>Enabled</c> (true; false ⇒ the route is 404 and
/// <c>operations.bulkEdit</c> / <c>bulkDelete</c> are false), <c>MaxRows</c> (1000 rows per request, 1..10000; more ⇒ 400
/// <c>bulk.tooManyRows</c>, also for "all rows matching the filter"), <c>MaxConcurrent</c> (4 runs per node, plus one per user ⇒ 429
/// <c>bulk.concurrent</c>) and <c>MaxDurationSeconds</c> (120 per run ⇒ 503 <c>timeout</c>, nothing written).
/// </summary>
public sealed class KeelBulkOptions
{
    public bool Enabled { get; set; } = true;
    public int MaxRows { get; set; } = 1000;
    public int MaxConcurrent { get; set; } = 4;
    public TimeSpan MaxDuration { get; set; } = TimeSpan.FromSeconds(120);

    public KeelBulkOptions ReadFrom(IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(section);
        int Int(string key, int value, int min, int max) =>
            section[key] is { Length: > 0 } s ? (int)Math.Clamp(long.Parse(s, CultureInfo.InvariantCulture), min, max) : value;
        if (section["Enabled"] is { Length: > 0 } enabled) Enabled = bool.Parse(enabled);
        MaxRows = Int("MaxRows", MaxRows, 1, 10_000);
        MaxConcurrent = Int("MaxConcurrent", MaxConcurrent, 1, 1000);
        MaxDuration = TimeSpan.FromSeconds(Int("MaxDurationSeconds", (int)MaxDuration.TotalSeconds, 5, 3600));
        return this;
    }
}

/// <summary>Per-node concurrency of bulk runs (one per (tenant, user), <see cref="KeelBulkOptions.MaxConcurrent"/> in all); a singleton
/// registered by <c>AddKeel</c>. Same rules as the import gate, separate counters.</summary>
public sealed class BulkGate
{
    private readonly Import.ImportGate _inner = new();

    /// <summary>Running bulk requests on this node.</summary>
    public int Running => _inner.Running;

    /// <summary>A lease to dispose when the run ends, or null when the caller or the node is at its limit.</summary>
    public IDisposable? TryEnter(Guid tenant, Guid user, int maxConcurrent) => _inner.TryEnter(tenant, user, maxConcurrent);
}
