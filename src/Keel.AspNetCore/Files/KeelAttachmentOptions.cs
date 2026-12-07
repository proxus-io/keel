using System.Globalization;
using Keel.Metadata;
using Microsoft.Extensions.Configuration;

namespace Keel.AspNetCore.Files;

/// <summary>
/// Attachments of <c>[Attachments]</c> entities (<c>Keel:Attachments:*</c>): <c>Enabled</c> (true; false ⇒ the routes are 404 and the meta
/// has no <c>attachments</c>), <c>MaxBytes</c> (25 MiB per file, capped by <c>Keel:Files:HardMaxBytes</c>), <c>MaxCount</c> (50 per object,
/// 1..1000) and <c>Accept</c> (a ';'-separated allowlist of content types and extensions every attachment must also satisfy; empty = any).
/// An entity's own limits apply on top: the smaller size and count win, and a file must satisfy both Accept lists.
/// </summary>
public sealed class KeelAttachmentOptions
{
    public bool Enabled { get; set; } = true;
    public long MaxBytes { get; set; } = 25L * 1024 * 1024;
    public int MaxCount { get; set; } = 50;
    public IReadOnlyList<string> Accept { get; set; } = [];

    public KeelAttachmentOptions ReadFrom(IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(section);
        if (section["Enabled"] is { Length: > 0 } enabled) Enabled = bool.Parse(enabled);
        if (section["MaxBytes"] is { Length: > 0 } maxBytes) MaxBytes = Math.Max(1, long.Parse(maxBytes, CultureInfo.InvariantCulture));
        if (section["MaxCount"] is { Length: > 0 } maxCount) MaxCount = (int)Math.Clamp(long.Parse(maxCount, CultureInfo.InvariantCulture), 1, 1000);
        if (section["Accept"] is { } accept) Accept = ParseAccept(accept);
        return this;
    }

    /// <summary>Normalized entries (lower case, trimmed); script-capable types (SVG, HTML) are never accepted.</summary>
    public static IReadOnlyList<string> ParseAccept(string accept) =>
        [.. accept.Split(';').Select(a => a.Trim().ToLowerInvariant())
            .Where(a => a.Length > 0 && a is not ("image/svg+xml" or ".svg" or "text/html" or ".html" or ".htm" or ".xhtml" or "application/xhtml+xml"))
            .Distinct(StringComparer.Ordinal)];

    /// <summary>Effective size limit of an entity's attachments.</summary>
    public long MaxBytesOf(AttachmentsDescriptor attachments, long hardMax) =>
        Math.Min(Math.Min(attachments.MaxBytes > 0 ? attachments.MaxBytes : MaxBytes, MaxBytes), hardMax);

    /// <summary>Effective count limit of an entity's attachments.</summary>
    public int MaxCountOf(AttachmentsDescriptor attachments) =>
        Math.Min(attachments.MaxCount > 0 ? attachments.MaxCount : MaxCount, MaxCount);

    /// <summary>The Accept list shown to clients: the entity's list, else the host's (both are enforced).</summary>
    public IReadOnlyList<string> AcceptOf(AttachmentsDescriptor attachments) => attachments.Accept.Count > 0 ? attachments.Accept : Accept;
}
