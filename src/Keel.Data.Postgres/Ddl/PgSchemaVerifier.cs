using Keel.Metadata;
using Npgsql;

namespace Keel.Data.Postgres.Ddl;

/// <summary>
/// Compares the compiled model (<see cref="PgSchemaBuilder.Build"/>) with the live database: every table and column the model
/// expects must exist. A host started against a database whose migrations were not applied (or were applied from another
/// directory) would otherwise answer every query on the affected entities with a 500 (<c>42703 column does not exist</c>).
/// Reads <c>pg_catalog</c>, which every role may read, so it works as the application role. Extra tables or columns are ignored
/// (a newer database is compatible with an older host during rolling deployments).
/// </summary>
public static class PgSchemaVerifier
{
    private const string CatalogSql = """
        SELECT n.nspname::text, c.relname::text, a.attname::text
        FROM pg_catalog.pg_attribute a
        JOIN pg_catalog.pg_class c ON c.oid = a.attrelid
        JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
        WHERE c.relkind IN ('r', 'p') AND a.attnum > 0 AND NOT a.attisdropped
          AND n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname NOT LIKE 'pg\_%'
        """;

    /// <summary>Human-readable differences (empty when the database has every expected table and column).</summary>
    public static async Task<IReadOnlyList<string>> FindMissingAsync(NpgsqlDataSource dataSource, ModelRegistry registry,
        CancellationToken cancellationToken = default)
    {
        var existing = new HashSet<(string Schema, string Table, string Column)>();
        await using (var connection = await dataSource.OpenConnectionAsync(cancellationToken))
        await using (var command = new NpgsqlCommand(CatalogSql, connection))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
                existing.Add((reader.GetFieldValue<string>(0), reader.GetFieldValue<string>(1), reader.GetFieldValue<string>(2)));
        }
        return Compare(PgSchemaBuilder.Build(registry), existing);
    }

    /// <summary>The missing tables and columns of <paramref name="expected"/> given the existing (schema, table, column) triples.</summary>
    public static IReadOnlyList<string> Compare(PgSnapshot expected, IReadOnlySet<(string Schema, string Table, string Column)> existing)
    {
        var tables = existing.Select(e => (e.Schema, e.Table)).ToHashSet();
        var problems = new List<string>();
        foreach (var table in expected.Tables)
        {
            if (!tables.Contains((table.Schema, table.Name)))
            {
                problems.Add($"table {table.Schema}.{table.Name} ({table.Entity}) is missing");
                continue;
            }
            foreach (var column in table.Columns)
                if (!existing.Contains((table.Schema, table.Name, column.Name)))
                    problems.Add($"column {table.Schema}.{table.Name}.{column.Name} ({table.Entity}.{column.Member ?? column.Name}) is missing");
        }
        return problems;
    }
}
