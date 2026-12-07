using System.Text;

namespace Keel.Runtime.Text;

/// <summary>
/// Keel's string semantics, shared by the SQL compilers and <see cref="Evaluation.CriteriaEvaluator"/> so filters, sorting and
/// the in-memory checks (update/insert re-checks, tests) agree on every input, including Turkish, German and accented text.
/// <list type="bullet">
/// <item><b>Equality and ordering</b> (eq, ne, lt, le, gt, ge, between, in, ORDER BY, keyset): exact, case-sensitive Unicode
/// code point order — PostgreSQL text columns use <c>COLLATE "C"</c> (UTF-8 byte order = code point order); <see cref="Compare"/>
/// is the same order on UTF-16 strings (plain UTF-16 ordinal differs for supplementary characters vs U+E000..U+FFFF).</item>
/// <item><b>Case-insensitive patterns</b> (contains, startsWith, endsWith, lookup search): both sides are lowercased with
/// <see cref="Fold"/> — the Unicode <i>simple</i> lowercase mapping, one code point to one code point, without locale tailoring
/// (PostgreSQL: <c>lower(x COLLATE "pg_c_utf8")</c>). Then the pattern must occur literally (ordinal). Consequences, by design:
/// <c>İ</c> (U+0130) and <c>I</c> both fold to <c>i</c>, while <c>ı</c> (dotless i) stays distinct; <c>ẞ</c> folds to <c>ß</c>
/// but <c>ß</c> never matches <c>ss</c> (no full case folding); final sigma <c>ς</c> is not equal to <c>σ</c>/<c>Σ</c>;
/// strings are not Unicode-normalized (precomposed <c>é</c> ≠ <c>e</c> + U+0301).</item>
/// </list>
/// The fold table is pinned to PostgreSQL 18 (Unicode 16.0) instead of .NET's culture/ICU casing, which differs on U+0130 and on
/// newer Unicode versions; an exhaustive parity test compares every code point with the server.
/// </summary>
public static class KeelText
{
    /// <summary>The PostgreSQL collation whose <c>lower()</c> is <see cref="Fold"/> (builtin provider, C.UTF-8, PostgreSQL 17+).</summary>
    public const string FoldCollation = "pg_c_utf8";

    /// <summary>The 400 message for text rejected by <see cref="IsStorable"/>.</summary>
    public const string NotStorableMessage = "Text must not contain NUL (U+0000) characters or unpaired UTF-16 surrogates.";

    /// <summary>
    /// Whether every store can hold and compare the text: no U+0000 (PostgreSQL <c>text</c>/<c>jsonb</c> cannot hold it) and no
    /// unpaired UTF-16 surrogate (not encodable as UTF-8). Client text is checked at the boundary so such input is a 400, not a 500.
    /// </summary>
    public static bool IsStorable(ReadOnlySpan<char> text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\0') return false;
            if (!char.IsSurrogate(c)) continue;
            if (!char.IsHighSurrogate(c) || i + 1 >= text.Length || !char.IsLowSurrogate(text[i + 1])) return false;
            i++;
        }
        return true;
    }

    /// <summary>Unicode simple lowercase mapping of one code point (identity when unmapped).</summary>
    public static int Fold(int codePoint)
    {
        if (codePoint < 0x80) return codePoint is >= 'A' and <= 'Z' ? codePoint + 32 : codePoint;
        var runs = UnicodeLowerTable.Runs;
        int lo = 0, hi = runs.Length / 4 - 1;
        while (lo <= hi)
        {
            var mid = (lo + hi) >>> 1;
            var first = runs[mid * 4];
            if (codePoint < first) hi = mid - 1;
            else if (codePoint > runs[mid * 4 + 1]) lo = mid + 1;
            else return (codePoint - first) % runs[mid * 4 + 2] == 0 ? codePoint + runs[mid * 4 + 3] : codePoint;
        }
        return codePoint;
    }

    /// <summary>Lowercases <paramref name="value"/> per code point with <see cref="Fold(int)"/> (lone surrogates are kept).</summary>
    public static string Fold(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var i = 0;
        for (; i < value.Length; i++)
        {
            var c = value[i];
            if (c >= 0x80 || c is >= 'A' and <= 'Z') break;
        }
        if (i == value.Length) return value;

        var sb = new StringBuilder(value.Length);
        sb.Append(value, 0, i);
        Span<char> buffer = stackalloc char[2];
        while (i < value.Length)
        {
            if (Rune.DecodeFromUtf16(value.AsSpan(i), out var rune, out var consumed) != System.Buffers.OperationStatus.Done)
            {
                sb.Append(value[i]); // lone surrogate: no case mapping
                i++;
                continue;
            }
            var folded = Fold(rune.Value);
            if (folded == rune.Value) sb.Append(value, i, consumed);
            else sb.Append(buffer[..new Rune(folded).EncodeToUtf16(buffer)]);
            i += consumed;
        }
        return sb.ToString();
    }

    /// <summary>Case-sensitive comparison in Unicode code point order (= PostgreSQL <c>COLLATE "C"</c> on UTF-8).</summary>
    public static int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return -1;
        if (y is null) return 1;
        var n = Math.Min(x.Length, y.Length);
        for (var i = 0; i < n; i++)
        {
            var a = x[i];
            var b = y[i];
            if (a == b) continue;
            // Surrogates (U+D800..U+DFFF) encode code points above U+FFFF: move them above U+E000..U+FFFF.
            if (a >= 0xD800 && b >= 0xD800) return Rank(a) - Rank(b);
            return a - b;
        }
        return x.Length - y.Length;
    }

    private static int Rank(char c) => c >= 0xE000 ? c - 0x800 : c + 0x2000;

    /// <summary>contains: <c>Fold(value)</c> contains <c>Fold(pattern)</c> literally.</summary>
    public static bool Contains(string value, string pattern) => Fold(value).Contains(Fold(pattern), StringComparison.Ordinal);

    /// <summary>startsWith under <see cref="Fold(string)"/>.</summary>
    public static bool StartsWith(string value, string pattern) => Fold(value).StartsWith(Fold(pattern), StringComparison.Ordinal);

    /// <summary>endsWith under <see cref="Fold(string)"/>.</summary>
    public static bool EndsWith(string value, string pattern) => Fold(value).EndsWith(Fold(pattern), StringComparison.Ordinal);
}
