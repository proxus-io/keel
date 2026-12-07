namespace Keel.Runtime.Files;

/// <summary>
/// Content type from magic bytes: the client's Content-Type and file extension are hints only. Recognizes the raster images that may
/// be previewed (PNG, JPEG, GIF, WebP), PDF and ZIP containers; everything else is unknown (null).
/// </summary>
public static class ContentSniffer
{
    /// <summary>Bytes needed to recognize every known type.</summary>
    public const int HeaderBytes = 16;

    public const string Png = "image/png";
    public const string Jpeg = "image/jpeg";
    public const string Gif = "image/gif";
    public const string WebP = "image/webp";
    public const string Pdf = "application/pdf";
    public const string Zip = "application/zip";
    public const string OctetStream = "application/octet-stream";

    /// <summary>Types <see cref="Sniff"/> recognizes from magic bytes: a client hint for one of them is only believed when sniffed.</summary>
    public static bool IsSniffable(string contentType) => IsRasterImage(contentType) || contentType is Pdf or Zip;

    /// <summary>Raster types that may be shown inline (never SVG: it is script-capable).</summary>
    public static bool IsRasterImage(string contentType) => contentType is Png or Jpeg or Gif or WebP;

    private static ReadOnlySpan<byte> PngMagic => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static ReadOnlySpan<byte> JpegMagic => [0xFF, 0xD8, 0xFF];
    private static ReadOnlySpan<byte> ZipMagic => [0x50, 0x4B, 0x03, 0x04];
    private static ReadOnlySpan<byte> ZipEmptyMagic => [0x50, 0x4B, 0x05, 0x06];

    public static string? Sniff(ReadOnlySpan<byte> header)
    {
        if (header.StartsWith(PngMagic)) return Png;
        if (header.StartsWith(JpegMagic)) return Jpeg;
        if (header.StartsWith("GIF87a"u8) || header.StartsWith("GIF89a"u8)) return Gif;
        if (header.Length >= 12 && header.StartsWith("RIFF"u8) && header[8..12].SequenceEqual("WEBP"u8)) return WebP;
        if (header.StartsWith("%PDF-"u8)) return Pdf;
        if (header.StartsWith(ZipMagic) || header.StartsWith(ZipEmptyMagic)) return Zip;
        return null;
    }

    /// <summary>
    /// Stored type of an upload: the sniffed type; else the client hint when the member accepts it explicitly (e.g. ".dxf" / text
    /// types the sniffer cannot recognize); else application/octet-stream. A hint naming a type the sniffer recognizes (PNG, JPEG, GIF,
    /// WebP, PDF, ZIP) is never trusted: those bytes would have been sniffed. Image members accept only sniffed raster types (null = reject).
    /// </summary>
    public static string? Resolve(ReadOnlySpan<byte> header, string? clientHint, IReadOnlyList<string> accept, bool image)
    {
        var sniffed = Sniff(header);
        if (image) return sniffed is not null && IsRasterImage(sniffed) ? sniffed : null;
        if (sniffed is not null) return sniffed;
        var hint = clientHint?.Split(';')[0].Trim().ToLowerInvariant();
        if (!string.IsNullOrEmpty(hint) && hint != "image/svg+xml" && !hint.StartsWith("text/html", StringComparison.Ordinal)
            && !IsSniffable(hint) && accept.Contains(hint, StringComparer.Ordinal))
            return hint;
        return OctetStream;
    }

    /// <summary>Whether a stored type / file name satisfies an Accept list (empty = anything); entries are types or ".ext".</summary>
    public static bool Accepts(IReadOnlyList<string> accept, string contentType, string fileName)
    {
        if (accept.Count == 0) return true;
        foreach (var a in accept)
        {
            if (a.StartsWith('.') ? fileName.EndsWith(a, StringComparison.OrdinalIgnoreCase) : string.Equals(a, contentType, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
