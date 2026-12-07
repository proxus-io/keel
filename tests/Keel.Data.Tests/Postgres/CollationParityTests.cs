using Keel.Runtime.Text;
using Npgsql;

namespace Keel.Data.Tests.Postgres;

/// <summary>
/// <see cref="KeelText"/> must be exactly what PostgreSQL does: the fold table against every Unicode code point, and the
/// compiled pattern/ordering expressions against a multilingual corpus (Turkish, German, accented Latin, Greek, Cyrillic,
/// supplementary characters, LIKE metacharacters).
/// </summary>
public sealed class CollationParityTests(PostgresFixture pg)
{
    internal static readonly string[] Corpus =
    [
        "İstanbul", "istanbul", "ISTANBUL", "Istanbul", "ıstanbul", "IŞIK", "ışık", "Işık", "işik", "Şişli", "ŞİŞLİ", "Ğ ğ", "Ü ü Ö ö Ç ç",
        "Straße", "STRASSE", "strasse", "GROẞ", "groß", "Ärger", "ärger", "Œuvre", "Crème Brûlée", "CRÈME", "Ñandú", "Ångström",
        "Øre", "ΣΊΣΥΦΟΣ", "σίσυφος", "ДОБРО", "добро", "é", "é", "Ǆ ǅ ǆ", "K", "K", "ﬁ", "Ａ", "ａ", "😀 emoji", "𐐀𐐨",
        "", "�", "50% off", "a_b", "back\\slash", "", " ", "mixed Case İı Iİ",
    ];

    internal static readonly string[] Patterns =
    [
        "i", "İ", "I", "ı", "is", "IS", "İS", "ış", "IŞ", "şiş", "ŞİŞ", "ss", "SS", "ß", "ẞ", "ä", "Ä", "œ", "È", "ñ", "å",
        "σ", "Σ", "ς", "д", "Д", "́", "ǅ", "ǆ", "k", "K", "ﬁ", "fi", "ａ", "Ａ", "😀", "𐐨", "𐐀", "%", "_", "\\", "", " ",
    ];

    private async Task<NpgsqlConnection> OpenAsync()
    {
        var connection = new NpgsqlConnection(pg.AdminConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    [Fact]
    public async Task Fold_table_matches_postgres_lower_for_every_code_point()
    {
        await using var connection = await OpenAsync();
        var server = new Dictionary<int, int>();
        await using (var command = new NpgsqlCommand(
            $"""
            SELECT cp, ascii(lower(chr(cp) COLLATE "{KeelText.FoldCollation}")), length(lower(chr(cp) COLLATE "{KeelText.FoldCollation}"))
            FROM generate_series(1, 1114111) AS cp WHERE cp NOT BETWEEN 55296 AND 57343
              AND lower(chr(cp) COLLATE "{KeelText.FoldCollation}") <> chr(cp)
            """, connection))
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                Assert.Equal(1, reader.GetInt32(2)); // simple mapping: one code point to one code point
                server[reader.GetInt32(0)] = reader.GetInt32(1);
            }
        }
        var mismatches = new List<string>();
        for (var cp = 1; cp <= 0x10FFFF; cp++)
        {
            if (cp is >= 0xD800 and <= 0xDFFF) continue;
            var expected = server.GetValueOrDefault(cp, cp);
            var actual = KeelText.Fold(cp);
            if (expected != actual) mismatches.Add($"U+{cp:X4}: server U+{expected:X4}, KeelText U+{actual:X4}");
        }
        Assert.True(mismatches.Count == 0, string.Join("\n", mismatches.Take(50)));
        Assert.Equal(1460, server.Count);
    }

    [Fact]
    public async Task Patterns_and_ordering_match_postgres_on_a_multilingual_corpus()
    {
        await using var connection = await OpenAsync();
        // The exact expressions the compiler emits: lower(x COLLATE "pg_c_utf8") LIKE lower(p COLLATE "pg_c_utf8"), and "C" order.
        var like = PostgresDialect.Instance.ILike("v", "p");
        await using var command = new NpgsqlCommand(
            $"""
            SELECT v, pat, {PostgresDialect.Instance.ILike("v", "'%' || p || '%'")}, {PostgresDialect.Instance.ILike("v", "p || '%'")},
                   {PostgresDialect.Instance.ILike("v", "'%' || p")}, {like}
            FROM unnest($1::text[]) AS v, unnest($2::text[]) AS pat,
                 LATERAL (SELECT replace(replace(replace(pat, '\', '\\'), '%', '\%'), '_', '\_') AS p) AS escaped
            """, connection);
        command.Parameters.Add(new NpgsqlParameter<string[]> { TypedValue = Corpus });
        command.Parameters.Add(new NpgsqlParameter<string[]> { TypedValue = Patterns });
        var mismatches = new List<string>();
        var rows = 0;
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                rows++;
                var (v, p) = (reader.GetString(0), reader.GetString(1));
                Check("contains", KeelText.Contains(v, p), reader.GetBoolean(2));
                Check("startsWith", KeelText.StartsWith(v, p), reader.GetBoolean(3));
                Check("endsWith", KeelText.EndsWith(v, p), reader.GetBoolean(4));
                Check("equalsIgnoringCase", KeelText.Fold(v) == KeelText.Fold(p), reader.GetBoolean(5));

                void Check(string op, bool keel, bool server)
                {
                    if (keel != server) mismatches.Add($"{op}('{v}', '{p}'): Keel {keel}, PostgreSQL {server}");
                }
            }
        }
        Assert.Equal(Corpus.Length * Patterns.Length, rows);
        Assert.True(mismatches.Count == 0, string.Join("\n", mismatches));

        await using var order = new NpgsqlCommand("""SELECT v FROM unnest($1::text[]) AS v ORDER BY v COLLATE "C" """, connection);
        order.Parameters.Add(new NpgsqlParameter<string[]> { TypedValue = [.. Corpus, .. Patterns] });
        var serverOrder = new List<string>();
        await using (var reader = await order.ExecuteReaderAsync())
            while (await reader.ReadAsync()) serverOrder.Add(reader.GetString(0));
        string[] keelOrder = [.. Corpus.Concat(Patterns).Order(Comparer<string>.Create(KeelText.Compare))];
        Assert.Equal(keelOrder, serverOrder);
    }
}
