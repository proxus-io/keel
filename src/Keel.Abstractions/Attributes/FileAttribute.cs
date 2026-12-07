namespace Keel;

/// <summary>
/// A file attachment: the <c>Guid?</c> member holds the id of a <c>keel.file</c> row (composite FK, restrict). Upload with
/// <c>POST /api/files?entity=&amp;member=</c>, then save the returned id in the member; download with
/// <c>GET /api/data/{entityId}/{id}/files/{member}</c> (read permission on the object and the member). The generic UI uses the
/// <c>image</c> editor for <see cref="Image"/> members and the <c>file</c> editor otherwise.
/// </summary>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class FileAttribute : Attribute
{
    /// <summary>Largest accepted upload in bytes; 0 = <c>Keel:Files:MaxBytes</c> (10 MiB). Always capped by <c>Keel:Files:HardMaxBytes</c>.</summary>
    public long MaxBytes { get; set; }

    /// <summary>Accepted content types and extensions, separated by ';' (e.g. <c>"application/pdf;.dxf"</c>). Null = any file.</summary>
    public string? Accept { get; set; }

    /// <summary>Raster images only (PNG, JPEG, GIF, WebP; verified from the file's bytes, never SVG); previewed inline.</summary>
    public bool Image { get; set; }
}
