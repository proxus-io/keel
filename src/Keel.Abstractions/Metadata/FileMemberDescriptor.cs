namespace Keel.Metadata;

/// <summary>Upload rules of a <see cref="FileAttribute"/> member (generated; never built by reflection).</summary>
public sealed class FileMemberDescriptor
{
    /// <summary>Largest accepted upload in bytes; 0 = the host's <c>Keel:Files:MaxBytes</c>.</summary>
    public long MaxBytes { get; init; }

    /// <summary>Accepted content types (<c>image/png</c>) and extensions (<c>.dxf</c>); empty = any file.</summary>
    public IReadOnlyList<string> Accept { get; init; } = [];

    /// <summary>Raster images only (sniffed PNG / JPEG / GIF / WebP).</summary>
    public bool Image { get; init; }
}
