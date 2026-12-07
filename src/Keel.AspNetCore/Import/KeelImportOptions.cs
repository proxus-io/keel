using System.Globalization;
using Keel.Runtime.Import;
using Microsoft.Extensions.Configuration;

namespace Keel.AspNetCore.Import;

/// <summary>
/// CSV/XLSX import with preview (<c>Keel:Import:*</c>): <c>Enabled</c> (true; false ⇒ the routes are 404 and <c>operations.import</c> is
/// false), file limits (<c>MaxBytes</c> 10 MiB, <c>MaxRows</c> 10000, <c>MaxAtomicRows</c> 5000, <c>MaxColumns</c> 100,
/// <c>MaxCellChars</c> 32767), XLSX hardening (<c>MaxUncompressedBytes</c> 200 MiB, <c>MaxPartBytes</c> 64 MiB, <c>MaxZipEntries</c> 1000,
/// <c>MaxSharedStrings</c> 1,000,000, <c>MaxSharedStringChars</c> 20,000,000), <c>MaxReferenceValues</c> (5000 per column),
/// <c>BatchSize</c> (200 rows per transaction, 1..1000), <c>TtlMinutes</c> (120: job lifetime), <c>PreviewMaxAgeMinutes</c> (30: preview
/// freshness for commit), <c>MaxPendingPerUser</c> (5), <c>MaxPreviewsPerImport</c> (20), <c>MaxConcurrent</c> (4 runs per node, plus one
/// per user) and <c>MaxDurationSeconds</c> (600 per run).
/// </summary>
public sealed class KeelImportOptions
{
    public bool Enabled { get; set; } = true;
    public ImportLimits Limits { get; set; } = ImportLimits.Default;
    public int BatchSize { get; set; } = 200;
    public TimeSpan Ttl { get; set; } = TimeSpan.FromMinutes(120);
    public TimeSpan PreviewMaxAge { get; set; } = TimeSpan.FromMinutes(30);
    public int MaxPendingPerUser { get; set; } = 5;
    public int MaxPreviewsPerImport { get; set; } = 20;
    public int MaxConcurrent { get; set; } = 4;
    public TimeSpan MaxDuration { get; set; } = TimeSpan.FromSeconds(600);

    public KeelImportOptions ReadFrom(IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(section);
        static long Long(string s) => long.Parse(s, CultureInfo.InvariantCulture);
        int Int(string key, int value, int min, int max) => section[key] is { Length: > 0 } s ? (int)Math.Clamp(Long(s), min, max) : value;
        long Big(string key, long value, long min, long max) => section[key] is { Length: > 0 } s ? Math.Clamp(Long(s), min, max) : value;
        if (section["Enabled"] is { Length: > 0 } enabled) Enabled = bool.Parse(enabled);
        var l = Limits;
        Limits = l with
        {
            MaxBytes = Big("MaxBytes", l.MaxBytes, 1024, 1024L * 1024 * 1024),
            MaxRows = Int("MaxRows", l.MaxRows, 1, 1_000_000),
            MaxAtomicRows = Int("MaxAtomicRows", l.MaxAtomicRows, 1, 1_000_000),
            MaxColumns = Int("MaxColumns", l.MaxColumns, 1, 16_384),
            MaxCellChars = Int("MaxCellChars", l.MaxCellChars, 1, 1_000_000),
            MaxUncompressedBytes = Big("MaxUncompressedBytes", l.MaxUncompressedBytes, 1024, 16L * 1024 * 1024 * 1024),
            MaxPartBytes = Big("MaxPartBytes", l.MaxPartBytes, 1024, 16L * 1024 * 1024 * 1024),
            MaxZipEntries = Int("MaxZipEntries", l.MaxZipEntries, 4, 100_000),
            MaxSharedStrings = Int("MaxSharedStrings", l.MaxSharedStrings, 1, 100_000_000),
            MaxSharedStringChars = Big("MaxSharedStringChars", l.MaxSharedStringChars, 1, 2_000_000_000),
            MaxReferenceValues = Int("MaxReferenceValues", l.MaxReferenceValues, 1, 1_000_000),
        };
        BatchSize = Int("BatchSize", BatchSize, 1, 1000);
        Ttl = TimeSpan.FromMinutes(Int("TtlMinutes", (int)Ttl.TotalMinutes, 5, 7 * 24 * 60));
        PreviewMaxAge = TimeSpan.FromMinutes(Int("PreviewMaxAgeMinutes", (int)PreviewMaxAge.TotalMinutes, 1, 24 * 60));
        MaxPendingPerUser = Int("MaxPendingPerUser", MaxPendingPerUser, 1, 1000);
        MaxPreviewsPerImport = Int("MaxPreviewsPerImport", MaxPreviewsPerImport, 1, 1000);
        MaxConcurrent = Int("MaxConcurrent", MaxConcurrent, 1, 1000);
        MaxDuration = TimeSpan.FromSeconds(Int("MaxDurationSeconds", (int)MaxDuration.TotalSeconds, 10, 24 * 3600));
        return this;
    }
}
