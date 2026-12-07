namespace Keel.Metadata;

/// <summary>The attachments of an entity (<see cref="AttachmentsAttribute"/>; generated, never built by reflection).</summary>
public sealed class AttachmentsDescriptor
{
    /// <summary>Largest number of attachments per object; 0 = the host's <c>Keel:Attachments:MaxCount</c>.</summary>
    public int MaxCount { get; init; }

    /// <summary>Largest file in bytes; 0 = the host's <c>Keel:Attachments:MaxBytes</c>.</summary>
    public long MaxBytes { get; init; }

    /// <summary>Accepted content types (<c>application/pdf</c>) and extensions (<c>.txt</c>); empty = the host allowlist.</summary>
    public IReadOnlyList<string> Accept { get; init; } = [];
}
