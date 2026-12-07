using Keel.Data.Postgres;
using Keel.Data.Postgres.Import;
using Keel.Security;

namespace Keel.Data.Tests.Postgres;

/// <summary>
/// <see cref="KeelSession.FlushAsync"/> (savepoint per flush, rebase on success, restore on failure), dry-run sessions, commit commands and
/// the import job store (owner binding, preview counter, commit claim).
/// </summary>
public sealed class FlushTests(PostgresFixture pg)
{
    private PostgresExecutor Journaled => new(pg.App, Pg) { Journal = new CommitJournal(Registry, Keel.Runtime.Audit.AuditPolicy.Default, OutboxRoutes.From([])) };

    private static KeelSession Open(PostgresExecutor executor, Guid tenant, Guid? user = null) =>
        KeelSession.Open(executor, new CurrentUser(user ?? Guid.CreateVersion7(), tenant, "manager", [SampleRoles.Manager]),
            Engine.For([SampleRoles.Manager]), SubMicrosecondNow());

    /// <summary>The current time with sub-microsecond ticks (as Linux clocks return; macOS clocks have 1 µs resolution): ProductLogic stamps
    /// UpdatedAt with the session's Now, so a flush only keeps the caller's instance when Now already has PostgreSQL's precision.</summary>
    private static DateTimeOffset SubMicrosecondNow()
    {
        var now = DateTimeOffset.UtcNow;
        return new DateTimeOffset(now.Ticks - now.Ticks % TimeSpan.TicksPerMicrosecond + 7, TimeSpan.Zero);
    }

    private Task<List<string>> Q(string sql) => pg.AdminQueryAsync(sql);

    private static Product New(KeelSession session, string sku, decimal price = 10m, decimal cost = 4m)
    {
        var p = session.Create<Product>();
        p.Name = sku;
        p.Sku = sku;
        p.Price = price;
        p.Cost = cost;
        return p;
    }

    [Fact]
    public async Task TwoFlushes_ThenCommit_JournalBothChanges()
    {
        var tenant = Guid.CreateVersion7();
        await using (var session = Open(Journaled, tenant))
        {
            var p = New(session, "F-1");
            await session.FlushAsync(session.Entry(p));
            Assert.Equal(0, p.UpdatedAt.Ticks % TimeSpan.TicksPerMicrosecond); // stamped with the session's Now: stored as-is, instance kept
            p.Price = 12m;
            await session.FlushAsync(session.Entry(p));
            Assert.Equal(["0"], await Q($"SELECT count(*) FROM inventory.product WHERE tenant_id = '{tenant}'")); // not committed yet
            await session.CommitAsync();
        }
        Assert.Equal(["1", "2"], await Q($"SELECT op::text FROM keel.audit_log WHERE tenant_id = '{tenant}' ORDER BY at, block_pos"));
        Assert.Equal(["12"], await Q($"SELECT trim_scale(price)::text FROM inventory.product WHERE tenant_id = '{tenant}'"));
    }

    [Fact]
    public async Task FailedFlush_RestoresEntries_UntracksNewOnes_AndTheSessionStaysUsable()
    {
        var tenant = Guid.CreateVersion7();
        await using (var session = Open(Journaled, tenant))
        {
            session.FirstObjectErrorsByMember = false;
            var a = New(session, "A");
            await session.FlushAsync(session.Entry(a));
            var version = session.Entry(a).Version;

            a.Price = 1m; // below cost: Validate fails
            var b = New(session, "B");
            var ex = await Assert.ThrowsAsync<KeelValidationException>(async () => await session.FlushAsync(session.Entry(a)));
            Assert.True(ex.Errors.ContainsKey(nameof(Product.Price))); // errorsFor keys the entry's errors by member
            // Restored to the state before the flush (the caller's changes included), then reverted by the caller.
            Assert.Equal(1m, ((Product)session.Entries[0].Object).Price);
            Assert.Equal(2, session.Entries.Count);
            session.Revert(session.Entries[1]);
            session.Revert(session.Entries[0]);
            var restored = (Product)session.Entries[0].Object;
            Assert.Equal(10m, restored.Price);
            Assert.Equal(version, session.Entries[0].Version);
            Assert.Single(session.Entries);
            Assert.Throws<InvalidOperationException>(() => session.Entry(b));
            Assert.Equal(["A"], await TxSkus(session));

            restored.Name = "A2";
            await session.FlushAsync(session.Entries[0]);
            await session.CommitAsync();
        }
        Assert.Equal(["A2|10"], await Q($"SELECT name || '|' || trim_scale(price)::text FROM inventory.product WHERE tenant_id = '{tenant}'"));
        // Create (first flush) and the rename; the failed price change left no trace.
        Assert.Equal(["1", "2"], await Q($"SELECT op::text FROM keel.audit_log WHERE tenant_id = '{tenant}' ORDER BY at, block_pos"));
        Assert.DoesNotContain(await Q($"SELECT changes FROM keel.audit_log WHERE tenant_id = '{tenant}'"), c => c.Contains("Price") && c.Contains("\"1\""));
    }

    private static async Task<List<string>> TxSkus(KeelSession session) =>
        [.. (await session.QueryAsync<Product>()).Select(p => p.Sku)];

    [Fact]
    public async Task DryRun_CannotCommit_AndRollsBack_CommitCommandsRunOnlyOnCommit()
    {
        var tenant = Guid.CreateVersion7();
        await using (var session = Open(Journaled, tenant))
        {
            session.DryRun = true;
            Assert.True(((Keel.Logic.IKeelSession)session).IsDryRun);
            var p = New(session, "D-1");
            await session.FlushAsync(session.Entry(p));
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await session.CommitAsync());
        }
        Assert.Equal(["0"], await Q($"SELECT count(*) FROM inventory.product WHERE tenant_id = '{tenant}'"));
        Assert.Equal(["0"], await Q($"SELECT count(*) FROM keel.audit_log WHERE tenant_id = '{tenant}'"));

        var importId = Guid.CreateVersion7();
        var user = Guid.CreateVersion7();
        var ctx = new CriteriaContext(user, tenant, DateTimeOffset.UtcNow);
        var store = new PgImportStore(pg.App);
        await store.InsertAsync(ctx, new NewImport(importId, Product.EntityId, "f.csv", 1, 3, new byte[32], "{}"), [], TimeSpan.FromHours(1));
        await using (var session = Open(Journaled, tenant, user))
        {
            New(session, "D-2");
            session.AddCommitCommand(PgImportStore.ProgressCommand(tenant, user, importId, "{\"status\":\"n\"}", "{\"created\":1}"));
        } // disposed without commit: the command never runs
        Assert.Null((await store.GetOwnAsync(ctx, importId))!.Result);
        await using (var session = Open(Journaled, tenant, user))
        {
            New(session, "D-3");
            session.AddCommitCommand(PgImportStore.ProgressCommand(tenant, user, importId, "{\"status\":\"n\"}", "{\"created\":1}"));
            session.RecordImportAudit(importId, "[{\"a\":\"$import\"}]");
            await session.CommitAsync();
        }
        Assert.Equal("{\"created\": 1}", (await store.GetOwnAsync(ctx, importId))!.Result);
        Assert.Equal(["6"], await Q($"SELECT op::text FROM keel.audit_log WHERE tenant_id = '{tenant}' AND entity_id = 'Keel.Import'"));
    }

    [Fact]
    public async Task ImportStore_OwnerBinding_PreviewCounter_AndClaimRace()
    {
        var tenant = Guid.CreateVersion7();
        var owner = new CriteriaContext(Guid.CreateVersion7(), tenant, DateTimeOffset.UtcNow);
        var other = new CriteriaContext(Guid.CreateVersion7(), tenant, DateTimeOffset.UtcNow);
        var foreign = new CriteriaContext(owner.UserId, Guid.CreateVersion7(), DateTimeOffset.UtcNow);
        var store = new PgImportStore(pg.App);
        var id = Guid.CreateVersion7();
        await store.InsertAsync(owner, new NewImport(id, Product.EntityId, "f.csv", 1, 3, new byte[32], "{}"), ["keel.import.cleanup"], TimeSpan.FromHours(1));
        Assert.NotNull(await store.GetOwnAsync(owner, id));
        Assert.Null(await store.GetOwnAsync(other, id));
        Assert.Null(await store.GetOwnAsync(foreign, id));
        Assert.False(await store.DeleteOwnAsync(other, id));
        Assert.Equal(1, await store.CountPendingAsync(owner));
        Assert.Equal(["1"], await Q($"SELECT count(*) FROM keel.outbox WHERE tenant_id = '{tenant}' AND topic = 'import.expire'"));

        Assert.True(await store.BeginPreviewAsync(owner, id, 2));
        Assert.True(await store.BeginPreviewAsync(owner, id, 2));
        Assert.False(await store.BeginPreviewAsync(owner, id, 2));
        Assert.False(await store.BeginPreviewAsync(other, id, 99));
        await store.SavePreviewAsync(owner, id, "h", "{\"status\":\"n\"}");

        Assert.Null(await store.ClaimCommitAsync(owner, id, "other-hash", TimeSpan.FromMinutes(30)));
        var claims = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => store.ClaimCommitAsync(owner, id, "h", TimeSpan.FromMinutes(30))));
        Assert.Single(claims, c => c is not null);
        Assert.False(await store.DeleteOwnAsync(owner, id)); // committing
        await store.FinishAsync(owner, id, ImportStatus.Committed, null, "{\"created\":1}");
        var job = (await store.GetOwnAsync(owner, id))!;
        Assert.Equal(ImportStatus.Committed, job.Status);
        Assert.NotNull(job.CommittedAt);
        Assert.Equal(0, await store.CountPendingAsync(owner));
        Assert.True(await store.DeleteOwnAsync(owner, id));
    }
}
