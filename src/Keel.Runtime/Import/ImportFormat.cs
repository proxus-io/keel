using System.Text;
using Keel.Runtime.I18n;

namespace Keel.Runtime.Import;

/// <summary>
/// Format, encoding and delimiter detection of import files. The format comes from the content (magic bytes), never from the file
/// name or the client's Content-Type: ZIP ⇒ XLSX (the package then checks the workbook content type, so .xlsm / .xlsb are refused),
/// OLE2 (legacy .xls), PDF and images ⇒ 400 <c>import.unsupportedFormat</c>, anything else is CSV text.
/// </summary>
public static class ImportFormat
{
    public const string Utf8 = "utf-8";
    public const string Utf16 = "utf-16";
    public const string Utf16Le = "utf-16le";
    public const string Utf16Be = "utf-16be";
    public const string Windows1254 = "windows-1254";
    public const string Windows1252 = "windows-1252";
    public const string Iso88599 = "iso-8859-9";

    /// <summary>Encodings a client may choose for CSV.</summary>
    public static IReadOnlyList<string> Encodings { get; } = [Utf8, Utf16Le, Utf16Be, Windows1254, Windows1252, Iso88599];

    /// <summary>The delimiters CSV detection considers (and a client may choose).</summary>
    public static IReadOnlyList<char> Delimiters { get; } = [',', ';', '\t', '|'];

    /// <summary>The format of a file from its first bytes; unsupported binary formats are a 400.</summary>
    public static ImportFileFormat Detect(ReadOnlySpan<byte> head)
    {
        if (head.StartsWith("PK\x03\x04"u8)) return ImportFileFormat.Xlsx;
        if (Starts(head, 0xD0, 0xCF, 0x11, 0xE0) || head.StartsWith("%PDF"u8) || Starts(head, 0x89, (byte)'P', (byte)'N', (byte)'G')
            || Starts(head, 0xFF, 0xD8, 0xFF) || head.StartsWith("GIF8"u8) || head.StartsWith("PK\x05\x06"u8))
            throw KeelImportException.Bad(ImportMessageCodes.UnsupportedFormat);
        return ImportFileFormat.Csv;
    }

    public static string Name(ImportFileFormat format) => format == ImportFileFormat.Xlsx ? "xlsx" : "csv";

    /// <summary>The decoder of an encoding name (<see cref="Encodings"/>, plus <c>utf-16</c> = little endian); null when unknown.
    /// UTF-8 is strict: invalid bytes fail the read (400 <c>import.malformed</c>).</summary>
    public static Encoding? GetEncoding(string? name) => name?.ToLowerInvariant() switch
    {
        Utf8 or "utf8" => new UTF8Encoding(false, throwOnInvalidBytes: true),
        Utf16 or Utf16Le => new UnicodeEncoding(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: false),
        Utf16Be => new UnicodeEncoding(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: false),
        Windows1254 => LegacyEncodings.Windows1254,
        Windows1252 => LegacyEncodings.Windows1252,
        Iso88599 or "latin5" => LegacyEncodings.Iso88599,
        _ => null,
    };

    /// <summary>Length of the byte order mark at the start of <paramref name="head"/> and the encoding it names (null: none).</summary>
    public static (int Length, string? Encoding) Bom(ReadOnlySpan<byte> head) =>
        Starts(head, 0xEF, 0xBB, 0xBF) ? (3, Utf8)
        : Starts(head, 0xFF, 0xFE) ? (2, Utf16Le)
        : Starts(head, 0xFE, 0xFF) ? (2, Utf16Be)
        : (0, null);

    /// <summary>
    /// The encoding of a CSV stream (position restored): a BOM decides; otherwise a strict UTF-8 probe of the whole stream; otherwise the
    /// locale's legacy code page (<c>tr</c> ⇒ windows-1254, else windows-1252).
    /// </summary>
    public static async ValueTask<string> DetectEncodingAsync(Stream stream, string locale, CancellationToken cancellationToken)
    {
        var start = stream.Position;
        var buffer = new byte[64 * 1024];
        try
        {
            var read = await ReadAtLeastAsync(stream, buffer, 3, cancellationToken);
            if (Bom(buffer.AsSpan(0, read)) is { Encoding: { } bom }) return bom;
            var decoder = new UTF8Encoding(false, throwOnInvalidBytes: true).GetDecoder();
            var chars = new char[buffer.Length + 4];
            try
            {
                while (read > 0)
                {
                    decoder.GetChars(buffer, 0, read, chars, 0, flush: false);
                    read = await stream.ReadAsync(buffer, cancellationToken);
                }
                decoder.GetChars(buffer, 0, 0, chars, 0, flush: true);
                return Utf8;
            }
            catch (DecoderFallbackException)
            {
                return LegacyDefault(locale);
            }
        }
        finally
        {
            stream.Position = start;
        }
    }

    /// <summary>The legacy code page assumed for a locale (Excel writes CSV in the system's ANSI code page).</summary>
    public static string LegacyDefault(string locale) =>
        locale.StartsWith("tr", StringComparison.OrdinalIgnoreCase) ? Windows1254 : Windows1252;

    /// <summary>The most frequent of <see cref="Delimiters"/> outside quotes in the first line; <c>,</c> when there is none.</summary>
    public static char DetectDelimiter(ReadOnlySpan<char> text)
    {
        Span<int> counts = stackalloc int[4];
        var quoted = false;
        foreach (var c in text)
        {
            if (c == '"') quoted = !quoted;
            else if (!quoted && c is '\r' or '\n') break;
            else if (!quoted)
                for (var i = 0; i < 4; i++)
                    if (c == Delimiters[i]) counts[i]++;
        }
        var best = 0;
        for (var i = 1; i < 4; i++)
            if (counts[i] > counts[best]) best = i;
        return counts[best] == 0 ? ',' : Delimiters[best];
    }

    public static string DelimiterName(char c) => c switch { ',' => "comma", ';' => "semicolon", '\t' => "tab", '|' => "pipe", _ => "comma" };

    public static char? ParseDelimiter(string? name) => name switch
    {
        "comma" or "," => ',',
        "semicolon" or ";" => ';',
        "tab" or "\t" => '\t',
        "pipe" or "|" => '|',
        _ => null,
    };

    private static bool Starts(ReadOnlySpan<byte> head, params ReadOnlySpan<byte> prefix) => head.StartsWith(prefix);

    internal static async ValueTask<int> ReadAtLeastAsync(Stream stream, byte[] buffer, int minimum, CancellationToken cancellationToken)
    {
        var total = 0;
        while (total < minimum)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(total), cancellationToken);
            if (n == 0) break;
            total += n;
        }
        return total;
    }
}
