using System.Text;
using Keel.Runtime.Sql;
using Keel.Tests.Shared;
using Npgsql;

namespace Keel.Data.Tests.Postgres;

/// <summary>PostgreSQL's fold (<c>lower(x COLLATE "pg_c_utf8")</c>) and compiled LIKE against the shared vectors (every code point is
/// covered by <see cref="CollationParityTests"/>).</summary>
public sealed class FoldVectorTests(PostgresFixture pg)
{
    private static string Lit(string s) => "convert_from('\\x" + Convert.ToHexString(Encoding.UTF8.GetBytes(s)) + "'::bytea, 'UTF8')";

    [Fact]
    public async Task Fold_and_patterns_match_the_shared_vectors()
    {
        await using var connection = new NpgsqlConnection(pg.AdminConnectionString);
        await connection.OpenAsync();
        foreach (var (input, expected) in FoldVectors.Fold())
        {
            await using var command = new NpgsqlCommand($"SELECT lower({Lit(input)} COLLATE \"pg_c_utf8\")", connection);
            Assert.Equal(expected, (string?)await command.ExecuteScalarAsync());
        }
        foreach (var (value, pattern, op, expected) in FoldVectors.Match())
        {
            var p = SqlText.EscapeLike(pattern);
            p = op switch { "contains" => "%" + p + "%", "startsWith" => p + "%", _ => "%" + p };
            await using var command = new NpgsqlCommand("SELECT " + PostgresDialect.Instance.ILike(Lit(value), Lit(p)), connection);
            Assert.True(expected == (bool)(await command.ExecuteScalarAsync())!, $"{value} {op} {pattern}");
        }
    }
}
