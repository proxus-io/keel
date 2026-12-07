using Keel.Data.Postgres;
using Keel.Data.Postgres.Migrations;
using Npgsql;

namespace Keel.Data.Tests.Postgres;

/// <summary>
/// Monthly audit partitions: <c>keel migrate apply</c> creates the current and next month, and a month whose rows already sit in the
/// DEFAULT partition is created by moving them (instead of failing as before).
/// </summary>
public sealed class AuditPartitionTests(PostgresFixture pg)
{
    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private async Task<string> MigratedDatabaseAsync(DateTimeOffset now)
    {
        var database = await pg.CreateDatabaseAsync("audit_part");
        await using var owner = new NpgsqlSlimDataSourceBuilder(pg.OwnerConnectionString(database)).Build();
        await new MigrationRunner(owner, new FixedTime(now)).ApplyAsync(pg.DatabaseDirectory);
        return database;
    }

    private static string Insert(string at) => $"""
        INSERT INTO keel.audit_log (tenant_id, at, user_id, user_name, op, entity_id, object_id, changes, block_seq, block_pos, row_hash, chain_hash)
        VALUES (gen_random_uuid(), '{at}', gen_random_uuid(), 'u', 1, 'X.Y', gen_random_uuid(), '{"{}"}', 1, 0, '\x00', '\x00') RETURNING 1
        """;

    private Task<List<string>> PartitionsAsync(string database) => pg.AdminQueryAsync(
        "SELECT c.relname FROM pg_inherits i JOIN pg_class c ON c.oid = i.inhrelid WHERE i.inhparent = 'keel.audit_log'::regclass ORDER BY 1", database);

    [Fact]
    public async Task MigrateApply_CreatesCurrentAndNextMonth_SoRowsNeverLandInDefault()
    {
        var database = await MigratedDatabaseAsync(new DateTimeOffset(2031, 12, 20, 10, 0, 0, TimeSpan.Zero));
        Assert.Equal(["audit_log_203112", "audit_log_203201", "audit_log_default"], await PartitionsAsync(database));
        await pg.AdminQueryAsync(Insert("2031-12-21T00:00:00Z"), database);
        Assert.Equal(["0"], await pg.AdminQueryAsync("SELECT count(*) FROM keel.audit_log_default", database));
        Assert.Equal(["1"], await pg.AdminQueryAsync("SELECT count(*) FROM keel.audit_log_203112", database));
    }

    [Fact]
    public async Task RowsAlreadyInDefault_AreMovedIntoTheNewPartition()
    {
        var database = await MigratedDatabaseAsync(new DateTimeOffset(2031, 1, 5, 0, 0, 0, TimeSpan.Zero));
        // Rows of a month without a partition land in DEFAULT (no maintenance ran for months).
        await pg.AdminQueryAsync(Insert("2031-06-01T00:00:00Z"), database);
        await pg.AdminQueryAsync(Insert("2031-06-30T23:59:59Z"), database);
        await pg.AdminQueryAsync(Insert("2031-07-01T00:00:00Z"), database);
        var before = await pg.AdminQueryAsync("SELECT string_agg(id::text || encode(row_hash, 'hex'), ',' ORDER BY id) FROM keel.audit_log", database);
        Assert.Equal(["3"], await pg.AdminQueryAsync("SELECT count(*) FROM keel.audit_log_default", database));

        await using var owner = new NpgsqlSlimDataSourceBuilder(pg.OwnerConnectionString(database)).Build();
        var lines = await AuditPartitions.EnsureAsync(owner, new DateTimeOffset(2031, 6, 10, 0, 0, 0, TimeSpan.Zero), ahead: 1);
        Assert.Equal(["audit_log_203106: created (2 row(s) moved from the default partition)",
            "audit_log_203107: created (1 row(s) moved from the default partition)"], lines);
        Assert.Equal(["0"], await pg.AdminQueryAsync("SELECT count(*) FROM keel.audit_log_default", database));
        Assert.Equal(["2"], await pg.AdminQueryAsync("SELECT count(*) FROM keel.audit_log_203106", database));
        // Same rows, same bytes (audit chains stay valid), and the moved partition got the parent's indexes.
        Assert.Equal(before, await pg.AdminQueryAsync("SELECT string_agg(id::text || encode(row_hash, 'hex'), ',' ORDER BY id) FROM keel.audit_log", database));
        Assert.Equal(["4"], await pg.AdminQueryAsync("SELECT count(*) FROM pg_indexes WHERE schemaname = 'keel' AND tablename = 'audit_log_203106'", database));
        // Idempotent; the application role still reads through the parent only.
        Assert.All(await AuditPartitions.EnsureAsync(owner, new DateTimeOffset(2031, 6, 10, 0, 0, 0, TimeSpan.Zero), 1),
            l => Assert.EndsWith(": exists", l, StringComparison.Ordinal));
    }
}
