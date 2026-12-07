using Npgsql;

namespace Keel.Data.Postgres.Settings;

/// <summary>Reads the ICU collations PostgreSQL offers (<c>pg_catalog</c>, usable with the database encoding) for user-facing sorting
/// (<see cref="Keel.Runtime.Text.SortCollations"/>). Empty on a server built without ICU.</summary>
public static class PgCollations
{
    public static async Task<IReadOnlySet<string>> IcuAsync(KeelPostgresDataSource dataSource, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var command = new NpgsqlCommand(
            "SELECT collname FROM pg_catalog.pg_collation WHERE collprovider = 'i' AND collnamespace = 'pg_catalog'::regnamespace "
            + "AND collname LIKE '%-x-icu' AND collencoding IN (-1, pg_catalog.pg_char_to_encoding(pg_catalog.getdatabaseencoding()))",
            connection);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var names = new HashSet<string>(StringComparer.Ordinal);
        while (await reader.ReadAsync(ct)) names.Add(reader.GetString(0));
        return names;
    }
}
