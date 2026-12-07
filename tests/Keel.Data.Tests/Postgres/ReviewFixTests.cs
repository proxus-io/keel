using Keel.Data.Postgres;
using Keel.Data.Postgres.Ddl;
using Keel.Data.Tests.Probe;
using Keel.Runtime.Text;
using Npgsql;

namespace Keel.Data.Tests.Postgres;

/// <summary>Stage-D review fixes against a real PostgreSQL: schema drift detection, text errors, per-object capabilities.</summary>
public sealed class ReviewFixTests(PostgresFixture pg)
{
    [Fact]
    public async Task Schema_verifier_finds_nothing_on_a_migrated_database_as_the_app_role()
    {
        Assert.Empty(await PgSchemaVerifier.FindMissingAsync(pg.App.DataSource, Registry));
    }

    [Fact]
    public async Task Schema_verifier_reports_every_table_of_an_unmigrated_database()
    {
        var empty = await pg.CreateDatabaseAsync("drift");
        await using var other = NpgsqlDataSource.Create(pg.AppConnectionString(empty));
        var missing = await PgSchemaVerifier.FindMissingAsync(other, Registry);
        var tables = PgSchemaBuilder.Build(Registry).Tables;
        Assert.Equal(tables.Select(t => $"table {t.Schema}.{t.Name} ({t.Entity}) is missing"), missing);
    }

    [Fact]
    public void Schema_verifier_reports_a_missing_column()
    {
        var snapshot = PgSchemaBuilder.Build(Registry);
        var bucket = snapshot.Tables.Single(t => t.Entity == Bucket.EntityId);
        var owner = bucket.Columns.Single(c => c.Member == nameof(Bucket.OwnerId));
        var existing = snapshot.Tables.SelectMany(t => t.Columns.Select(c => (t.Schema, t.Name, c.Name)))
            .Where(c => c != (bucket.Schema, bucket.Name, owner.Name)).ToHashSet();
        Assert.Equal([$"column {bucket.Schema}.{bucket.Name}.{owner.Name} ({Bucket.EntityId}.OwnerId) is missing"],
            PgSchemaVerifier.Compare(snapshot, existing));
    }

    [Fact]
    public async Task Text_the_server_cannot_store_maps_to_400()
    {
        // What PostgreSQL really answers for a NUL in a text parameter (the boundary rejects it earlier; this is defense in depth).
        await using var connection = await pg.App.DataSource.OpenConnectionAsync();
        await using var command = new NpgsqlCommand("SELECT $1::text", connection) { Parameters = { new() { Value = "a\0b" } } };
        var ex = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteScalarAsync());
        Assert.Equal(PostgresErrorCodes.CharacterNotInRepertoire, ex.SqlState);
        foreach (var state in new[] { ex.SqlState, PostgresErrorCodes.UntranslatableCharacter })
        {
            var mapped = Assert.IsType<KeelQueryException>(PgErrors.Map(new PostgresException("x", "ERROR", "ERROR", state)));
            Assert.Equal(KeelText.NotStorableMessage, mapped.Message);
            Assert.Equal(400, mapped.StatusCode);
        }
    }

    [Fact]
    public async Task Get_by_key_reports_whether_the_caller_may_write_and_delete_this_object()
    {
        var ctx = NewContext();
        var admin = Admin(AllTypes.Descriptor);
        var mine = await ExecutorTests.CreateAsync(pg, Bucket.Descriptor, $$"""{"Name":"mine","OwnerId":"{{ctx.UserId}}"}""", Admin(Bucket.Descriptor), ctx);
        var theirs = await ExecutorTests.CreateAsync(pg, Bucket.Descriptor, $$"""{"Name":"theirs","OwnerId":"{{Guid.NewGuid()}}"}""", Admin(Bucket.Descriptor), ctx);
        async Task<(bool Write, bool Delete)> Capabilities(System.Text.Json.JsonElement bucket, EntityPermissions perms)
        {
            var probe = await ExecutorTests.CreateAsync(pg, AllTypes.Descriptor,
                $$"""{"Name":"p","Token":"{{Guid.NewGuid()}}","At":"2026-01-01T00:00:00Z","Utc":"2026-01-01T00:00:00Z","Day":"2026-01-01","Shade":"Blue","Data":{},"BucketId":"{{bucket.GetProperty("Id").GetGuid()}}"}""", admin, ctx);
            var got = await ExecutorTests.GetAsync(pg, AllTypes.Descriptor, probe.GetProperty("Id").GetGuid(), perms, ctx);
            return (got.GetProperty("$canWrite").GetBoolean(), got.GetProperty("$canDelete").GetBoolean());
        }

        var keeper = As(AllTypes.Descriptor, ProbeRoles.BucketKeeper);
        Assert.Equal((true, false), await Capabilities(mine, keeper));   // write scope = own buckets; no delete grant
        Assert.Equal((false, false), await Capabilities(theirs, keeper)); // readable, but outside the write scope
        Assert.Equal((true, true), await Capabilities(theirs, admin));
    }
}
