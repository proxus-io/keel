namespace Keel.Runtime.Files;

/// <summary>Verdict of an antivirus scan.</summary>
public enum FileScanResult : byte
{
    NotScanned = 0,
    Clean = 1,
    Infected = 2,
    Skipped = 3,
}

/// <summary>What is known about an upload when it is scanned (the name is already sanitized, the type sniffed).</summary>
public sealed record FileFacts(string FileName, string ContentType, long Size, byte[] Sha256);

/// <summary>
/// Antivirus hook, called right after the blob is stored and before the file row exists. <see cref="FileScanResult.Infected"/> deletes
/// the blob and answers 400 <c>keel.file.rejected</c> without saying why; with <c>Keel:Files:RequireScan</c>, Skipped counts as a
/// rejection too.
/// </summary>
public interface IFileScanner
{
    ValueTask<FileScanResult> ScanAsync(BlobKey key, Stream content, FileFacts facts, CancellationToken ct);
}

/// <summary>Default scanner: scans nothing.</summary>
public sealed class SkipScanner : IFileScanner
{
    public static readonly SkipScanner Instance = new();

    public ValueTask<FileScanResult> ScanAsync(BlobKey key, Stream content, FileFacts facts, CancellationToken ct) =>
        ValueTask.FromResult(FileScanResult.Skipped);
}
