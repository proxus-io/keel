namespace Keel;

/// <summary>
/// Gives an <see cref="EntityAttribute"/> class an attachments panel: any number of files per object (multi-file upload, list, download,
/// preview, delete). The bytes live in the blob store, the metadata in <c>keel.attachment</c> / <c>keel.file</c> (tenant row-level
/// security). Permissions follow the owner object: reading the object lists and downloads its attachments, writing it adds and removes
/// them; <c>RoleBuilder.DenyAttachments</c> hides them from a role. Adding and removing is audited on the owner (when it is audited) and
/// sent as a live change. Limits: the attribute's values, capped by <c>Keel:Attachments:*</c> (size, count, content-type allowlist);
/// types are sniffed from the bytes, never trusted from the client. Validated by the generator (KEEL044).
/// <code>
/// [Entity, Attachments(MaxCount = 20, MaxBytes = 5 * 1024 * 1024, Accept = "application/pdf;image/png;image/jpeg;.txt")]
/// public sealed partial class Issue { ... }
/// </code>
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class AttachmentsAttribute : Attribute
{
    /// <summary>Largest number of attachments per object; 0 = <c>Keel:Attachments:MaxCount</c> (default 50). At most 1000.</summary>
    public int MaxCount { get; set; }

    /// <summary>Largest file in bytes; 0 = <c>Keel:Attachments:MaxBytes</c> (default 25 MiB). Always capped by <c>Keel:Files:HardMaxBytes</c>.</summary>
    public long MaxBytes { get; set; }

    /// <summary>Accepted content types and extensions separated by ';' (e.g. <c>"application/pdf;.txt"</c>). Null = the host allowlist
    /// (<c>Keel:Attachments:Accept</c>), or any file when that is empty too.</summary>
    public string? Accept { get; set; }
}
