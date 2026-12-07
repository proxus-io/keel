using System.Text;
using Keel.Runtime.Sql;
using Keel.Runtime.Text;
using Keel.Tests.Shared;

namespace Keel.Data.Tests.ClickHouse;

/// <summary>ClickHouse text search folds exactly like <see cref="KeelText"/> (and PostgreSQL, and the client's foldText): the shared vectors,
/// the compiled LIKE, and every Unicode code point.</summary>
public sealed class FoldParityTests(ClickHouseFixture ch)
{
    private static string Lit(string s) => "unhex('" + Convert.ToHexString(Encoding.UTF8.GetBytes(s)) + "')";

    [Fact]
    public async Task Fold_and_patterns_match_the_shared_vectors()
    {
        var fold = FoldVectors.Fold();
        var folded = await ch.Client.QueryScalarAsync(
            "SELECT arrayStringConcat([" + string.Join(", ", fold.Select(v => "hex(" + ClickHouseDialect.Fold(Lit(v.Input)) + ")")) + "], ',')");
        Assert.Equal(fold.Select(v => Convert.ToHexString(Encoding.UTF8.GetBytes(v.Expected))), folded.Split(','));

        var match = FoldVectors.Match();
        var like = match.Select(m =>
        {
            var p = SqlText.EscapeLike(m.Pattern);
            p = m.Op switch { "contains" => "%" + p + "%", "startsWith" => p + "%", _ => "%" + p };
            return "toString(" + ClickHouseDialect.Instance.ILike(Lit(m.Value), Lit(p)) + ")";
        });
        var matched = await ch.Client.QueryScalarAsync("SELECT arrayStringConcat([" + string.Join(", ", like) + "], ',')");
        Assert.Equal(match.Select(m => m.Expected ? "1" : "0"), matched.Split(','));
    }

    /// <summary>Uppercase letters added in Unicode 17.0 (Latin U+A7CE/U+A7D2/U+A7D4, Beria Erfe U+16EA0..U+16EB8): ClickHouse's ICU
    /// lowercases them, PostgreSQL 18 (Unicode 16.0, KeelText) treats them as unassigned. The one documented difference.</summary>
    private static bool Unicode17Uppercase(int cp) => cp is 0xA7CE or 0xA7D2 or 0xA7D4 or (>= 0x16EA0 and <= 0x16EB8);

    [Fact]
    public async Task Fold_matches_KeelText_for_every_code_point()
    {
        // UTF-8 of each code point built in SQL; only code points whose fold changes them are returned (cp:hex of the fold).
        const string utf8 = "multiIf(cp < 128, char(cp), cp < 2048, char(192 + intDiv(cp, 64), 128 + cp % 64), cp < 65536, "
            + "char(224 + intDiv(cp, 4096), 128 + intDiv(cp, 64) % 64, 128 + cp % 64), "
            + "char(240 + intDiv(cp, 262144), 128 + intDiv(cp, 4096) % 64, 128 + intDiv(cp, 64) % 64, 128 + cp % 64))";
        var result = await ch.Client.QueryScalarAsync(
            "SELECT arrayStringConcat(groupArray(concat(toString(cp), ':', hex(f))), ',') FROM (SELECT number AS cp, " + utf8 + " AS s, "
            + ClickHouseDialect.Fold("s") + " AS f FROM numbers(1, 1114111) WHERE cp NOT BETWEEN 55296 AND 57343) WHERE f != s");
        var server = result.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(e => e.Split(':'))
            .ToDictionary(e => int.Parse(e[0], System.Globalization.CultureInfo.InvariantCulture), e => Encoding.UTF8.GetString(Convert.FromHexString(e[1])));
        var mismatches = new List<string>();
        for (var cp = 1; cp <= 0x10FFFF; cp++)
        {
            if (cp is >= 0xD800 and <= 0xDFFF || Unicode17Uppercase(cp)) continue;
            var expected = KeelText.Fold(cp);
            var actual = server.TryGetValue(cp, out var s) ? s : char.ConvertFromUtf32(cp);
            if (actual != char.ConvertFromUtf32(expected))
                mismatches.Add($"U+{cp:X4}: ClickHouse {string.Join(' ', actual.EnumerateRunes().Select(r => $"U+{r.Value:X4}"))}, KeelText U+{expected:X4}");
        }
        Assert.True(mismatches.Count == 0, $"{mismatches.Count} mismatches: " + string.Join("; ", mismatches.Take(40)));
    }
}
