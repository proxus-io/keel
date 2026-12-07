namespace Keel.Runtime.Files;

/// <summary>Location of a stored file: built only from the tenant and file GUIDs, never from user input.</summary>
public readonly record struct BlobKey(Guid TenantId, Guid FileId)
{
    /// <summary><c>{tenant:N}/{id[..2]}/{id:N}</c> — the tenant is part of every path; the two-hex-digit shard keeps folders small.</summary>
    public string RelativePath
    {
        get
        {
            var id = FileId.ToString("N");
            return TenantId.ToString("N") + "/" + id[..2] + "/" + id;
        }
    }
}

/// <summary>Result of a completed write: the byte count and SHA-256 computed while copying.</summary>
public sealed record BlobWritten(long Size, byte[] Sha256);

/// <summary>
/// Binary storage of uploaded files (filesystem by default; replaceable, e.g. by an S3-compatible store). Metadata, permissions and
/// tenant isolation live in <c>keel.file</c>; the store only maps a <see cref="BlobKey"/> to bytes.
/// </summary>
public interface IBlobStore
{
    /// <summary>
    /// Copies <paramref name="content"/> to the blob, hashing and counting while copying. More than <paramref name="maxBytes"/> bytes
    /// throws <see cref="KeelFileTooLargeException"/> (413) and leaves no blob behind; the blob becomes visible only when complete.
    /// </summary>
    ValueTask<BlobWritten> PutAsync(BlobKey key, Stream content, long maxBytes, CancellationToken ct);

    /// <summary>The blob's bytes, or null when there is none.</summary>
    ValueTask<Stream?> OpenReadAsync(BlobKey key, CancellationToken ct);

    /// <summary>Removes the blob; idempotent.</summary>
    ValueTask DeleteAsync(BlobKey key, CancellationToken ct);
}

/// <summary>413 <c>keel.file.tooLarge</c>: an upload exceeds the member's (or the host's) size limit.</summary>
public sealed class KeelFileTooLargeException : KeelException
{
    public KeelFileTooLargeException(long maxBytes)
        : base(413, I18n.TextSource.Format(I18n.MessageCodes.Template(I18n.MessageCodes.FileTooLarge), [("max", Invariant(maxBytes))]))
    {
        MaxBytes = maxBytes;
        Args = [new("max", Invariant(maxBytes))];
    }

    private static string Invariant(long value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public long MaxBytes { get; }

    public override string? Code { get; init; } = I18n.MessageCodes.FileTooLarge;

    public override void WriteExtensions(System.Text.Json.Utf8JsonWriter writer) => writer.WriteNumber("maxBytes", MaxBytes);
}
