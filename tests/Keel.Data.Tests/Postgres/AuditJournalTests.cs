using Keel.Data.Postgres;
using Keel.Events;
using Keel.Runtime.Audit;
using Npgsql;

namespace Keel.Data.Tests.Postgres;

/// <summary>
/// The commit journal on a real database: audit rows and outbox rows are written by the committing transaction itself, the per-tenant
/// hash chain stays contiguous under concurrent writers, and <see cref="AuditVerifier"/> detects edited, removed and truncated rows.
/// </summary>
public sealed class AuditJournalTests(PostgresFixture pg)
{
    private sealed class Probe(string name, params string[] topics) : IKeelEventHandler
    {
        public string Name => name;
        public IReadOnlyCollection<string> Topics => topics;
        public ValueTask HandleAsync(KeelEvent e, KeelEventContext context, CancellationToken cancellationToken) => default;
    }

    private PostgresExecutor Journaled(string consumer) => new(pg.App, Pg)
    {
        Journal = new CommitJournal(Registry, AuditPolicy.Default,
            OutboxRoutes.From([new Probe(consumer, KeelTopics.EntityChangedOf(Product.EntityId)), new Probe(consumer + ".audit", KeelTopics.Audit)])),
    };

    private static async Task<Guid> CreateProductAsync(PostgresExecutor executor, Guid tenant, string name, string? reason = null)
    {
        await using var session = KeelSession.CreateSystem(executor, tenant, reason ?? "test", DateTimeOffset.UtcNow);
        var p = session.Create<Product>();
        p.Name = name;
        p.Sku = name + "-" + Guid.NewGuid().ToString("N")[..6];
        p.Price = 10m;
        p.Cost = 4m;
        p.OwnerId = Guid.CreateVersion7();
        await session.CommitAsync();
        return p.Id;
    }

    [Fact]
    public async Task AuditAndOutboxRows_AreWrittenByTheCommittingTransaction()
    {
        var consumer = "test." + Guid.NewGuid().ToString("N")[..8];
        var executor = Journaled(consumer);
        var tenant = Guid.CreateVersion7();
        var id = await CreateProductAsync(executor, tenant, "journal", reason: "import batch 7");

        // Same xmin ⇒ same transaction (no second commit could leave one without the other).
        var xmins = await pg.AdminQueryAsync($"""
            SELECT DISTINCT x FROM (
              SELECT xmin::text AS x FROM inventory.product WHERE id = '{id}'
              UNION ALL SELECT xmin::text FROM keel.audit_log WHERE tenant_id = '{tenant}'
              UNION ALL SELECT xmin::text FROM keel.outbox WHERE tenant_id = '{tenant}'
              UNION ALL SELECT xmin::text FROM keel.audit_head WHERE tenant_id = '{tenant}') AS t
            """);
        Assert.Single(xmins);
        Assert.Equal([$"1:{Product.EntityId}:{id}:import batch 7"], await pg.AdminQueryAsync(
            $"SELECT op || ':' || entity_id || ':' || object_id || ':' || reason FROM keel.audit_log WHERE tenant_id = '{tenant}'"));
        Assert.Equal([$"{consumer}:entity.changed", $"{consumer}.audit:audit"], await pg.AdminQueryAsync(
            $"SELECT consumer || ':' || topic FROM keel.outbox WHERE tenant_id = '{tenant}' ORDER BY consumer"));
        var payload = (await pg.AdminQueryAsync($"SELECT payload FROM keel.outbox WHERE tenant_id = '{tenant}' AND topic = 'entity.changed'")).Single();
        var changed = EntityChanged.Parse(Utf8(payload));
        Assert.Equal((Product.EntityId, "create", id), (changed.EntityId, changed.Op, changed.Ids.Single()));
        // A failing unit of work leaves nothing behind: the session throws before COMMIT, so neither rows nor head move.
        await using (var session = KeelSession.CreateSystem(executor, tenant, "test", DateTimeOffset.UtcNow))
        {
            var p = session.Create<Product>();
            p.Name = "bad";
            p.Sku = "bad";
            p.Price = 1m;
            p.Cost = 5m; // ProductLogic.Validate: price below cost
            await Assert.ThrowsAnyAsync<KeelException>(async () => await session.CommitAsync());
        }
        Assert.Equal(["1"], await pg.AdminQueryAsync($"SELECT count(*) FROM keel.audit_log WHERE tenant_id = '{tenant}'"));
        Assert.Equal(["1"], await pg.AdminQueryAsync($"SELECT seq FROM keel.audit_head WHERE tenant_id = '{tenant}'"));
    }

    [Fact]
    public async Task ConcurrentWriters_KeepOneContiguousChain_PerTenant()
    {
        var executor = Journaled("test.chain");
        var tenant = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        await Task.WhenAll(Enumerable.Range(0, 12).Select(i => CreateProductAsync(executor, i % 3 == 0 ? other : tenant, "c" + i)));

        var result = await AuditVerifier.VerifyAsync(pg.App.DataSource, tenant);
        Assert.True(result.Ok, result.Problem);
        Assert.Equal((8L, 8L), (result.Blocks, result.Rows));
        var foreign = await AuditVerifier.VerifyAsync(pg.App.DataSource, other);
        Assert.True(foreign.Ok, foreign.Problem);
        Assert.Equal(4L, foreign.Blocks);
        // RLS: the app role verifying tenant A sees none of B's rows (B's chain would not verify against A's head otherwise).
        Assert.Equal(["8"], await pg.AdminQueryAsync($"SELECT max(block_seq) FROM keel.audit_log WHERE tenant_id = '{tenant}'"));
    }

    [Fact]
    public async Task Tampering_IsDetected_EditRemoveTruncateAndHead()
    {
        var executor = Journaled("test.tamper");
        async Task<Guid> Tenant(int blocks)
        {
            var t = Guid.CreateVersion7();
            for (var i = 0; i < blocks; i++) await CreateProductAsync(executor, t, "t" + i);
            Assert.True((await AuditVerifier.VerifyAsync(pg.App.DataSource, t)).Ok);
            return t;
        }
        async Task<AuditVerifyResult> Broken(Guid t, string sql)
        {
            await pg.AdminQueryAsync(sql.Replace("{t}", t.ToString(), StringComparison.Ordinal) + " RETURNING 1");
            var r = await AuditVerifier.VerifyAsync(pg.App.DataSource, t);
            Assert.False(r.Ok);
            return r;
        }

        var edited = await Tenant(3);
        var row = (await pg.AdminQueryAsync($"SELECT id FROM keel.audit_log WHERE tenant_id = '{edited}' AND block_seq = 2")).Single();
        var r1 = await Broken(edited, "UPDATE keel.audit_log SET changes = replace(changes, '10', '99') WHERE tenant_id = '{t}' AND block_seq = 2");
        Assert.Equal(($"row {row} of block 2 was modified", Guid.Parse(row)), (r1.Problem, r1.RowId));

        var rehashed = await Tenant(3); // an attacker who also recomputes the row hash still breaks the chain
        var r2 = await Broken(rehashed, "UPDATE keel.audit_log SET row_hash = sha256(row_hash) WHERE tenant_id = '{t}' AND block_seq = 2");
        Assert.StartsWith("row ", r2.Problem);

        var removed = await Tenant(3);
        var r3 = await Broken(removed, "DELETE FROM keel.audit_log WHERE tenant_id = '{t}' AND block_seq = 2");
        Assert.Equal("block 2 is missing (next is 3)", r3.Problem);

        var truncated = await Tenant(3);
        var r4 = await Broken(truncated, "DELETE FROM keel.audit_log WHERE tenant_id = '{t}' AND block_seq = 3");
        Assert.Equal("head is ahead of the log (head block 3, last block 2)", r4.Problem);

        var head = await Tenant(2);
        var r5 = await Broken(head, "UPDATE keel.audit_head SET hash = sha256(hash) WHERE tenant_id = '{t}'");
        Assert.Equal("head hash differs from the last block", r5.Problem);

        // Verification from a later block starts at the stored chain hash of the block before it.
        var partial = await Tenant(4);
        Assert.Equal((true, 2L), await AuditVerifier.VerifyAsync(pg.App.DataSource, partial, fromBlock: 3) is var p ? (p.Ok, p.Blocks) : default);
    }

    [Fact]
    public async Task DispatcherRole_SeesEveryTenantsOutbox_AndNothingElse()
    {
        var consumer = "test." + Guid.NewGuid().ToString("N")[..8];
        var executor = Journaled(consumer);
        var a = Guid.CreateVersion7();
        var b = Guid.CreateVersion7();
        await CreateProductAsync(executor, a, "a");
        await CreateProductAsync(executor, b, "b");

        await using var dispatcher = NpgsqlDataSource.Create(pg.DispatcherConnectionString());
        var store = new PgOutboxStore(dispatcher);
        var claimed = await store.ClaimAsync([consumer], 10, TimeSpan.FromMinutes(1), CancellationToken.None);
        Assert.Equal(new[] { a, b }.Order(), claimed.Select(m => m.TenantId).Order());
        Assert.All(claimed, m => Assert.Equal(1, m.Attempts));
        Assert.Empty(await store.ClaimAsync([consumer], 10, TimeSpan.FromMinutes(1), CancellationToken.None)); // leased

        await using var connection = await dispatcher.OpenConnectionAsync();
        foreach (var sql in new[] { "SELECT count(*) FROM keel.audit_log", "SELECT count(*) FROM inventory.product", "INSERT INTO keel.outbox (tenant_id, consumer, topic, payload) VALUES (gen_random_uuid(), 'x', 'y', 'z')" })
        {
            await using var command = new NpgsqlCommand(sql, connection);
            Assert.Equal("42501", (await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteScalarAsync())).SqlState);
        }
    }

    [Fact]
    public async Task OutboxStore_FencesCompletion_BacksOff_DeadLetters_AndRetries()
    {
        var consumer = "test." + Guid.NewGuid().ToString("N")[..8];
        var tenant = Guid.CreateVersion7();
        await CreateProductAsync(Journaled(consumer), tenant, "o");
        await using var dispatcher = NpgsqlDataSource.Create(pg.DispatcherConnectionString());
        var store = new PgOutboxStore(dispatcher);

        var first = Assert.Single(await store.ClaimAsync([consumer], 10, TimeSpan.Zero, CancellationToken.None));
        var second = Assert.Single(await store.ClaimAsync([consumer], 10, TimeSpan.Zero, CancellationToken.None)); // lease expired
        Assert.Equal((first.Id, 2), (second.Id, second.Attempts));
        Assert.False(await store.CompleteAsync(first, CancellationToken.None));   // stale claimer: fenced
        Assert.False(await store.FailAsync(first, "late", TimeSpan.Zero, 3, CancellationToken.None));

        Assert.False(await store.FailAsync(second, "boom 2", TimeSpan.Zero, 3, CancellationToken.None));
        var third = Assert.Single(await store.ClaimAsync([consumer], 10, TimeSpan.Zero, CancellationToken.None));
        Assert.True(await store.FailAsync(third, "boom 3", TimeSpan.Zero, 3, CancellationToken.None)); // attempts 3 ⇒ dead
        Assert.Empty(await store.ClaimAsync([consumer], 10, TimeSpan.Zero, CancellationToken.None));
        var dead = (await store.ListAsync(true, 1000, CancellationToken.None)).Single(e => e.Consumer == consumer);
        Assert.Equal((true, 3, "boom 3"), (dead.Dead, dead.Attempts, dead.LastError));

        Assert.Equal(1, await store.RetryAsync(null, consumer, CancellationToken.None));
        var again = Assert.Single(await store.ClaimAsync([consumer], 10, TimeSpan.FromMinutes(1), CancellationToken.None));
        Assert.True(await store.CompleteAsync(again, CancellationToken.None));
        Assert.DoesNotContain(await store.ListAsync(false, 1000, CancellationToken.None), e => e.Consumer == consumer);
        Assert.Equal(1, await store.PurgeAsync(consumer + ".audit", CancellationToken.None));

        Assert.Equal(TimeSpan.FromSeconds(1.6), PgOutboxStore.Backoff(1, 0));
        Assert.Equal(TimeSpan.FromSeconds(2.4), PgOutboxStore.Backoff(1, 1));
        Assert.Equal(TimeSpan.FromSeconds(3600), PgOutboxStore.Backoff(40, 0.5));
    }
}
