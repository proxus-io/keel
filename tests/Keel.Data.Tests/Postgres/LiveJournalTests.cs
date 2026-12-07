using Keel.Data.Postgres;
using Keel.Runtime.Audit;
using Keel.Runtime.Live;
using Npgsql;

namespace Keel.Data.Tests.Postgres;

/// <summary>
/// Change notifications of the commit journal on a real database: <c>pg_notify</c> runs in the commit transaction, so a listener on the
/// same database hears it only after COMMIT and never for a rolled-back unit of work; groups carry the changed member indexes
/// (Baseline vs stored row) and many-to-many link changes; the local transport publishes only after a successful commit.
/// </summary>
public sealed class LiveJournalTests(PostgresFixture pg)
{
    private sealed class Sink : ILiveSink
    {
        public List<LiveBatch> Batches { get; } = [];
        public void Publish(LiveBatch batch) => Batches.Add(batch);
        public void ResetAll(string reason) { }
    }

    private static string Channel() => "keel_live_t" + Guid.NewGuid().ToString("N")[..10];

    private PostgresExecutor Executor(LiveTransport transport, string channel, ILiveSink? sink = null) => new(pg.App, Pg)
    {
        Journal = new CommitJournal(Registry, AuditPolicy.Default, OutboxRoutes.Empty)
        {
            Live = transport, LiveChannel = channel, LocalSink = sink, LiveMaxIds = 3,
        },
    };

    private async Task<(NpgsqlConnection Connection, List<string> Payloads)> ListenAsync(string channel)
    {
        var connection = new NpgsqlConnection(pg.AdminConnectionString);
        await connection.OpenAsync();
        var payloads = new List<string>();
        connection.Notification += (_, e) => { lock (payloads) payloads.Add(e.Payload); };
        await using var listen = new NpgsqlCommand($"LISTEN {channel}", connection);
        await listen.ExecuteNonQueryAsync();
        return (connection, payloads);
    }

    private static async Task DrainAsync(NpgsqlConnection connection, int milliseconds = 300)
    {
        while (await connection.WaitAsync(milliseconds)) { }
    }

    private static Product NewProduct(KeelSession session, string name)
    {
        var p = session.Create<Product>();
        p.Name = name;
        p.Sku = name + "-" + Guid.NewGuid().ToString("N")[..6];
        p.Price = 10m;
        p.Cost = 4m;
        p.OwnerId = Guid.CreateVersion7();
        return p;
    }

    [Fact]
    public async Task Notify_IsDeliveredOnCommit_NotBefore_AndNeverOnRollback()
    {
        var channel = Channel();
        var executor = Executor(LiveTransport.Postgres, channel);
        var (listener, payloads) = await ListenAsync(channel);
        await using var _ = listener;
        var tenant = Guid.CreateVersion7();
        var user = Guid.CreateVersion7();

        Guid id;
        await using (var session = KeelSession.Open(executor, new Keel.Security.CurrentUser(user, tenant, "u", [SampleRoles.Manager]),
                         Engine.For([SampleRoles.Manager]), DateTimeOffset.UtcNow))
        {
            id = NewProduct(session, "live").Id;
            await session.CommitAsync();
        }
        await DrainAsync(listener);
        var batch = LiveCodec.Decode(Assert.Single(payloads))!;
        Assert.Equal((tenant, user), (batch.TenantId, batch.ActorId));
        var group = Assert.Single(batch.Groups);
        Assert.Equal((Product.EntityId, LiveOp.Create, id), (group.EntityId, group.Op, group.Ids!.Single()));
        Assert.True(group.Versions!.Single() > 0);

        // NOTIFY inside an open transaction is not delivered until COMMIT.
        await using (var raw = new NpgsqlConnection(pg.AdminConnectionString))
        {
            await raw.OpenAsync();
            await using var tx = await raw.BeginTransactionAsync();
            await using (var notify = new NpgsqlCommand($"SELECT pg_notify('{channel}', 'early')", raw, tx)) await notify.ExecuteNonQueryAsync();
            await DrainAsync(listener);
            Assert.DoesNotContain("early", payloads);
            await tx.RollbackAsync();
        }

        // A failing unit of work (validation: price below cost) emits nothing.
        payloads.Clear();
        await using (var session = KeelSession.CreateSystem(executor, tenant, "test", DateTimeOffset.UtcNow))
        {
            var p = NewProduct(session, "bad");
            p.Cost = 50m;
            await Assert.ThrowsAnyAsync<KeelException>(async () => await session.CommitAsync());
        }
        await DrainAsync(listener);
        Assert.Empty(payloads);
    }

    [Fact]
    public async Task Groups_CarryChangedMembers_Links_AndCollapseToEntityWide()
    {
        var sink = new Sink();
        var executor = Executor(LiveTransport.Local, Channel(), sink);
        var tenant = Guid.CreateVersion7();
        Guid id, tag;
        await using (var session = KeelSession.CreateSystem(executor, tenant, "test", DateTimeOffset.UtcNow))
        {
            id = NewProduct(session, "members").Id;
            var t = session.Create<Tag>();
            t.Name = "tag-" + Guid.NewGuid().ToString("N")[..6];
            tag = t.Id;
            await session.CommitAsync();
        }
        Assert.Equal(["Inventory.Product:Create", "Inventory.Tag:Create"],
            sink.Batches.Single().Groups.Select(g => $"{g.EntityId}:{g.Op}").Order(StringComparer.Ordinal));

        sink.Batches.Clear();
        await using (var session = KeelSession.CreateSystem(executor, tenant, "test", DateTimeOffset.UtcNow))
        {
            var p = (await session.GetAsync<Product>(id, forUpdate: true))!;
            p.Cost = 5m;
            await session.CommitAsync();
        }
        var update = sink.Batches.Single().Groups.Single();
        Assert.Equal(LiveOp.Update, update.Op);
        var changed = update.Members.Select(i => Product.Descriptor.Members[i].Name).ToList();
        Assert.Contains(nameof(Product.Cost), changed);
        Assert.DoesNotContain(nameof(Product.Price), changed);
        Assert.Equal(Guid.Empty, sink.Batches.Single().ActorId); // system session

        // Written but unchanged: no event. A rolled-back local commit publishes nothing either.
        sink.Batches.Clear();
        await using (var session = KeelSession.CreateSystem(executor, tenant, "test", DateTimeOffset.UtcNow))
        {
            var p = (await session.GetAsync<Product>(id, forUpdate: true))!;
            p.Cost = 5m;
            await session.CommitAsync();
        }
        await using (var session = KeelSession.CreateSystem(executor, tenant, "test", DateTimeOffset.UtcNow))
        {
            var p = (await session.GetAsync<Product>(id, forUpdate: true))!;
            p.Cost = 500m; // above the price: validation fails
            await Assert.ThrowsAnyAsync<KeelException>(async () => await session.CommitAsync());
        }
        Assert.Empty(sink.Batches);

        await using (var session = KeelSession.CreateSystem(executor, tenant, "test", DateTimeOffset.UtcNow))
        {
            var p = (await session.GetAsync<Product>(id, forUpdate: true))!;
            Assert.Equal(1, await session.LinkAsync(p, Product.Collections.Tags, [tag]));
            await session.CommitAsync();
        }
        var link = sink.Batches.Single().Groups.Single();
        Assert.Equal((LiveOp.Link, "Tags", id), (link.Op, link.Collection, link.Ids!.Single()));

        // More objects than LiveMaxIds (3): entity-wide.
        sink.Batches.Clear();
        await using (var session = KeelSession.CreateSystem(executor, tenant, "test", DateTimeOffset.UtcNow))
        {
            for (var i = 0; i < 4; i++) NewProduct(session, "bulk" + i);
            await session.CommitAsync();
        }
        var bulk = sink.Batches.Single().Groups.Single();
        Assert.Equal((LiveOp.Create, (IReadOnlyList<Guid>?)null, (IReadOnlyList<long>?)null), (bulk.Op, bulk.Ids, bulk.Versions));
    }
}
