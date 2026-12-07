using System.Text;

namespace Keel.Runtime.Import;

/// <summary>
/// Built-in single-byte decoders for legacy CSV files (Excel's "CSV" on Turkish / Western Windows): windows-1254, windows-1252 and
/// iso-8859-9. Hosts run with invariant globalization and no CodePages provider, so the tables (0x80–0xFF) live here. Bytes a code page
/// leaves undefined decode to U+FFFD.
/// </summary>
public static class LegacyEncodings
{
    private const char X = '�';

    // windows-1252, 0x80–0x9F (0xA0–0xFF equal Latin-1).
    private static readonly char[] Cp1252High =
    [
        '€', X, '‚', 'ƒ', '„', '…', '†', '‡', 'ˆ', '‰', 'Š', '‹', 'Œ', X, 'Ž', X,
        X, '‘', '’', '“', '”', '•', '–', '—', '˜', '™', 'š', '›', 'œ', X, 'ž', 'Ÿ',
    ];

    /// <summary>The six Turkish letters that replace Latin-1 positions in windows-1254 and iso-8859-9.</summary>
    private static readonly (byte Byte, char Char)[] Turkish =
        [(0xD0, 'Ğ'), (0xDD, 'İ'), (0xDE, 'Ş'), (0xF0, 'ğ'), (0xFD, 'ı'), (0xFE, 'ş')];

    public static Encoding Windows1252 { get; } = new SingleByteEncoding("windows-1252", Table(cp1252: true, turkish: false));
    public static Encoding Windows1254 { get; } = new SingleByteEncoding("windows-1254", Table(cp1252: true, turkish: true));
    public static Encoding Iso88599 { get; } = new SingleByteEncoding("iso-8859-9", Table(cp1252: false, turkish: true));

    private static char[] Table(bool cp1252, bool turkish)
    {
        var table = new char[256];
        for (var i = 0; i < 256; i++) table[i] = (char)i;
        if (cp1252) Cp1252High.CopyTo(table, 0x80);
        if (cp1252 && turkish)
        {
            table[0x8E] = X; // windows-1254 leaves Ž / ž undefined
            table[0x9E] = X;
        }
        if (turkish)
            foreach (var (b, c) in Turkish) table[b] = c;
        return table;
    }

    private sealed class SingleByteEncoding : Encoding
    {
        private readonly string _name;
        private readonly char[] _table;
        private readonly Dictionary<char, byte> _reverse = [];

        public SingleByteEncoding(string name, char[] table)
        {
            _name = name;
            _table = table;
            for (var i = 255; i >= 0; i--)
                if (table[i] != X) _reverse[table[i]] = (byte)i;
        }

        public override string WebName => _name;
        public override string EncodingName => _name;
        public override bool IsSingleByte => true;
        public override int GetByteCount(char[] chars, int index, int count) => count;
        public override int GetMaxByteCount(int charCount) => charCount;
        public override int GetCharCount(byte[] bytes, int index, int count) => count;
        public override int GetMaxCharCount(int byteCount) => byteCount;

        public override int GetBytes(char[] chars, int charIndex, int charCount, byte[] bytes, int byteIndex)
        {
            for (var i = 0; i < charCount; i++) bytes[byteIndex + i] = _reverse.TryGetValue(chars[charIndex + i], out var b) ? b : (byte)'?';
            return charCount;
        }

        public override int GetChars(byte[] bytes, int byteIndex, int byteCount, char[] chars, int charIndex)
        {
            for (var i = 0; i < byteCount; i++) chars[charIndex + i] = _table[bytes[byteIndex + i]];
            return byteCount;
        }
    }
}
