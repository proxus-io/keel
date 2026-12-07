using System.Globalization;
using System.Text;

namespace Keel.Runtime.Files;

/// <summary>
/// Sanitizes client file names for storage and Content-Disposition. The name is display data only: storage paths are built from
/// GUIDs (<see cref="BlobKey"/>), so a name can never address a file.
/// </summary>
public static class FileNames
{
    public const int MaxUtf8Bytes = 255;
    public const string Fallback = "file";

    /// <summary>
    /// Last path segment (after normalizing <c>\</c> to <c>/</c>); control characters (C0, C1), bidi overrides and isolates
    /// (U+202A–U+202E, U+2066–U+2069), zero-width and other format characters removed; trimmed; "." and ".." rejected; at most
    /// 255 UTF-8 bytes (cut on a character boundary, keeping the extension when it fits); empty → "file". Unicode letters (ğüşöçı) stay.
    /// </summary>
    public static string Sanitize(string? name)
    {
        if (string.IsNullOrEmpty(name)) return Fallback;
        var normalized = name.Replace('\\', '/');
        var segment = normalized[(normalized.LastIndexOf('/') + 1)..];
        var sb = new StringBuilder(segment.Length);
        foreach (var rune in segment.EnumerateRunes())
        {
            if (IsUnsafe(rune)) continue;
            sb.Append(rune.ToString());
        }
        var clean = sb.ToString().Trim().TrimEnd('.', ' ');
        if (clean.Length == 0 || clean is "." or "..") return Fallback;
        return Truncate(clean);
    }

    private static bool IsUnsafe(Rune r)
    {
        var v = r.Value;
        if (v < 0x20 || v is >= 0x7F and <= 0x9F) return true;           // C0, DEL, C1
        if (v is >= 0x202A and <= 0x202E or >= 0x2066 and <= 0x2069) return true; // bidi embeddings, overrides, isolates
        if (v is '"' or '/' or '\\' or ':' or '*' or '?' or '<' or '>' or '|') return true; // header- and filesystem-hostile
        var category = Rune.GetUnicodeCategory(r);
        return category is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
            or UnicodeCategory.Surrogate or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned;
    }

    private static string Truncate(string name)
    {
        if (Encoding.UTF8.GetByteCount(name) <= MaxUtf8Bytes) return name;
        var dot = name.LastIndexOf('.');
        var extension = dot > 0 && name.Length - dot <= 16 ? name[dot..] : "";
        var budget = MaxUtf8Bytes - Encoding.UTF8.GetByteCount(extension);
        var sb = new StringBuilder();
        var used = 0;
        foreach (var rune in name[..^extension.Length].EnumerateRunes())
        {
            var bytes = rune.Utf8SequenceLength;
            if (used + bytes > budget) break;
            sb.Append(rune.ToString());
            used += bytes;
        }
        return sb.ToString().TrimEnd() + extension;
    }

    /// <summary>
    /// <c>attachment|inline; filename="ascii"; filename*=UTF-8''percent-encoded</c> (RFC 6266 / 5987). The ASCII fallback replaces
    /// non-ASCII characters with '_'.
    /// </summary>
    public static string ContentDisposition(string fileName, bool inline)
    {
        var safe = Sanitize(fileName);
        var ascii = new StringBuilder(safe.Length);
        foreach (var c in safe) ascii.Append(c is >= ' ' and < (char)0x7F and not '"' and not '\\' and not '%' ? c : '_');
        var encoded = new StringBuilder();
        foreach (var b in Encoding.UTF8.GetBytes(safe))
        {
            var c = (char)b;
            if (c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '.' or '_' or '~') encoded.Append(c);
            else encoded.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }
        return $"{(inline ? "inline" : "attachment")}; filename=\"{ascii}\"; filename*=UTF-8''{encoded}";
    }
}
