using Keel.Data.Postgres;
using Keel.Runtime.Numbering;
using Keel.Security;
using Npgsql;

namespace Keel.Data.Tests.Postgres;

/// <summary>
/// [AutoNumber] against PostgreSQL (<c>PurchaseOrder.Number</c> = <c>PO-{yyyy}-{0000}</c>, <c>ReceiptNumber</c> on the Receive
/// transition): per-tenant counters under RLS, unique and gapless under concurrency, no gap after a rollback, yearly reset and the
/// configured time zone, transition numbering, and ownership (callers cannot set the number, system sessions may).
/// </summary>
public sealed class AutoNumberTests(PostgresFixture pg)
{
    private static readonly DateTimeOffset May = new(2026, 5, 10, 9, 0, 0, TimeSpan.Zero);

    private static KeelSession Manager(PostgresExecutor executor, Guid tenant, DateTimeOffset now) =>
        KeelSession.Open(executor, new CurrentUser(Guid.CreateVersion7(), tenant, "manager", [SampleRoles.Manager]),
            Engine.For([SampleRoles.Manager]), now);

    private async Task<Guid> SupplierAsync(Guid tenant)
    {
        await using var system = KeelSession.CreateSystem(pg.Executor, tenant, "test", May);
        var s = system.Create<Supplier>();
        s.Name = "Acme";
        await system.CommitAsync();
        return s.Id;
    }

    private static async Task<PurchaseOrder> CreateAsync(PostgresExecutor executor, Guid tenant, Guid supplier, DateTimeOffset now)
    {
        await using var session = Manager(executor, tenant, now);
        var order = session.Create<PurchaseOrder>();
        order.SupplierId = supplier;
        await session.CommitAsync();
        return order;
    }

    private Task<List<string>> StoredNumbersAsync(Guid tenant) =>
        pg.AdminQueryAsync($"SELECT number FROM inventory.purchase_order WHERE tenant_id = '{tenant}' ORDER BY number");

    [Fact]
    public async Task Create_AssignsConsecutiveNumbers_PerTenant()
    {
        var (a, b) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        var (supplierA, supplierB) = (await SupplierAsync(a), await SupplierAsync(b));
        var first = await CreateAsync(pg.Executor, a, supplierA, May);
        Assert.Equal("PO-2026-0001", first.Number); // the tracked object carries the stored number after the commit
        await CreateAsync(pg.Executor, a, supplierA, May);
        Assert.Equal("PO-2026-0001", (await CreateAsync(pg.Executor, b, supplierB, May)).Number);

        // Several new objects of one commit get consecutive numbers in creation order.
        await using (var session = Manager(pg.Executor, a, May))
        {
            var orders = Enumerable.Range(0, 3).Select(_ => session.Create<PurchaseOrder>()).ToList();
            foreach (var o in orders) o.SupplierId = supplierA;
            await session.CommitAsync();
            Assert.Equal(["PO-2026-0003", "PO-2026-0004", "PO-2026-0005"], orders.Select(o => o.Number));
        }
        Assert.Equal(["PO-2026-0001", "PO-2026-0002", "PO-2026-0003", "PO-2026-0004", "PO-2026-0005"], await StoredNumbersAsync(a));
        Assert.Equal(["PO-2026-0001"], await StoredNumbersAsync(b));
        Assert.Equal(["5"], await pg.AdminQueryAsync(
            $"SELECT last_value FROM keel.number_sequence WHERE tenant_id = '{a}' AND entity_id = 'Inventory.PurchaseOrder' AND member = 'Number' AND scope = 'PO-2026-'"));
    }

    [Fact]
    public async Task ParallelCommits_GetUniqueGaplessNumbers()
    {
        var tenant = Guid.CreateVersion7();
        var supplier = await SupplierAsync(tenant);
        const int N = 24;
        var numbers = await Task.WhenAll(Enumerable.Range(0, N).Select(_ => Task.Run(async () =>
            (await CreateAsync(pg.Executor, tenant, supplier, May)).Number)));
        Assert.Equal(Enumerable.Range(1, N).Select(i => $"PO-2026-{i:0000}"), numbers.Order(StringComparer.Ordinal));
        Assert.Equal(N, (await StoredNumbersAsync(tenant)).Distinct().Count());
    }

    [Fact]
    public async Task RolledBackCommit_LeavesNoGap()
    {
        var tenant = Guid.CreateVersion7();
        var supplier = await SupplierAsync(tenant);
        Assert.Equal("PO-2026-0001", (await CreateAsync(pg.Executor, tenant, supplier, May)).Number);

        // The number is drawn in the commit, then the insert fails (unknown supplier): the whole transaction rolls back.
        await using (var session = Manager(pg.Executor, tenant, May))
        {
            var failed = session.Create<PurchaseOrder>();
            failed.SupplierId = Guid.CreateVersion7();
            await Assert.ThrowsAnyAsync<Exception>(async () => await session.CommitAsync());
            Assert.Equal("PO-2026-0002", failed.Number);
        }
        Assert.Equal("PO-2026-0002", (await CreateAsync(pg.Executor, tenant, supplier, May)).Number);
        Assert.Equal(["PO-2026-0001", "PO-2026-0002"], await StoredNumbersAsync(tenant));
    }

    [Fact]
    public async Task NewYear_RestartsTheCounter_InTheConfiguredZone()
    {
        var tenant = Guid.CreateVersion7();
        var supplier = await SupplierAsync(tenant);
        var newYearsEve = new DateTimeOffset(2026, 12, 31, 22, 30, 0, TimeSpan.Zero);
        Assert.Equal("PO-2026-0001", (await CreateAsync(pg.Executor, tenant, supplier, newYearsEve)).Number);
        Assert.Equal("PO-2026-0002", (await CreateAsync(pg.Executor, tenant, supplier, newYearsEve)).Number);
        Assert.Equal("PO-2027-0001", (await CreateAsync(pg.Executor, tenant, supplier, newYearsEve.AddHours(2))).Number);

        // 22:30 UTC on New Year's Eve is already 2027 in Istanbul (UTC+3).
        var istanbul = new PostgresExecutor(pg.App, Pg)
        {
            Numbering = new AutoNumberOptions { TimeZone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul") },
        };
        Assert.Equal("PO-2027-0002", (await CreateAsync(istanbul, tenant, supplier, newYearsEve)).Number);
    }

    [Fact]
    public async Task Transition_NumbersTheReceipt_OnlyWhenGranted()
    {
        var tenant = Guid.CreateVersion7();
        var supplier = await SupplierAsync(tenant);
        var order = await CreateAsync(pg.Executor, tenant, supplier, May);
        Assert.Null(order.ReceiptNumber);
        await using (var system = KeelSession.CreateSystem(pg.Executor, tenant, "test", May))
        {
            (await system.GetAsync<PurchaseOrder>(order.Id, forUpdate: true))!.Status = PurchaseOrderStatus.Ordered;
            await system.CommitAsync();
        }

        await using (var session = Manager(pg.Executor, tenant, May))
        {
            var loaded = (await session.GetAsync<PurchaseOrder>(order.Id, forUpdate: true))!;
            var receive = Registry.FindAction("Inventory.PurchaseOrder.StateMachine.Status.Receive")!.Transition!;
            session.AllowTransition(session.Entry(loaded), receive);
            loaded.Status = PurchaseOrderStatus.Received;
            await session.CommitAsync();
            Assert.Equal("GR-2605-0001", loaded.ReceiptNumber);
        }
        Assert.Equal(["GR-2605-0001"], await pg.AdminQueryAsync(
            $"SELECT receipt_number FROM inventory.purchase_order WHERE tenant_id = '{tenant}' AND id = '{order.Id}'"));

        // A direct state change (system session, no transition) assigns nothing.
        var other = await CreateAsync(pg.Executor, tenant, supplier, May);
        await using (var system = KeelSession.CreateSystem(pg.Executor, tenant, "test", May))
        {
            (await system.GetAsync<PurchaseOrder>(other.Id, forUpdate: true))!.Status = PurchaseOrderStatus.Received;
            await system.CommitAsync();
        }
        Assert.Equal([""], await pg.AdminQueryAsync(
            $"SELECT coalesce(receipt_number, '') FROM inventory.purchase_order WHERE tenant_id = '{tenant}' AND id = '{other.Id}'"));
    }

    [Fact]
    public async Task Callers_CannotSetTheNumber_SystemSessionsMay()
    {
        var tenant = Guid.CreateVersion7();
        var supplier = await SupplierAsync(tenant);
        await using (var session = Manager(pg.Executor, tenant, May))
        {
            var order = session.Create<PurchaseOrder>();
            order.SupplierId = supplier;
            order.Number = "PO-2026-9999";
            var ex = await Assert.ThrowsAsync<KeelForbiddenException>(async () => await session.CommitAsync());
            Assert.Equal(Runtime.I18n.MessageCodes.ForbiddenMember, ex.Code);
        }
        var stored = await CreateAsync(pg.Executor, tenant, supplier, May);
        Assert.Equal("PO-2026-0001", stored.Number); // the rejected commit consumed nothing
        await using (var session = Manager(pg.Executor, tenant, May))
        {
            (await session.GetAsync<PurchaseOrder>(stored.Id, forUpdate: true))!.Number = "PO-2026-0042";
            await Assert.ThrowsAsync<KeelForbiddenException>(async () => await session.CommitAsync());
        }

        // Trusted server code (an import) keeps its own number; the counter is not touched.
        await using (var system = KeelSession.CreateSystem(pg.Executor, tenant, "import", May))
        {
            var imported = system.Create<PurchaseOrder>();
            imported.SupplierId = supplier;
            imported.Number = "LEGACY-7";
            await system.CommitAsync();
        }
        Assert.Equal(["LEGACY-7", "PO-2026-0001"], await StoredNumbersAsync(tenant));
        Assert.Equal("PO-2026-0002", (await CreateAsync(pg.Executor, tenant, supplier, May)).Number);
    }

    [Fact]
    public async Task Counters_AreTenantIsolated_AndNeverDeletableByTheApp()
    {
        var (a, b) = (Guid.CreateVersion7(), Guid.CreateVersion7());
        await CreateAsync(pg.Executor, a, await SupplierAsync(a), May);
        await CreateAsync(pg.Executor, b, await SupplierAsync(b), May);

        await using var connection = await pg.App.DataSource.OpenConnectionAsync();
        await using var tx = await connection.BeginTransactionAsync();
        await using (var batch = new NpgsqlBatch(connection, tx))
        {
            batch.BatchCommands.Add(pg.App.ContextCommand(new CriteriaContext(Guid.CreateVersion7(), a, May)));
            await batch.ExecuteNonQueryAsync();
        }
        async Task<object?> Scalar(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection, tx);
            return await command.ExecuteScalarAsync();
        }
        Assert.Equal($"{a}", Convert.ToString(await Scalar("SELECT string_agg(DISTINCT tenant_id::text, ',') FROM keel.number_sequence")));
        Assert.Equal(0L, await Scalar($"UPDATE keel.number_sequence SET last_value = 0 WHERE tenant_id = '{b}' RETURNING 1") ?? 0L);
        var denied = await Assert.ThrowsAsync<PostgresException>(() => Scalar($"DELETE FROM keel.number_sequence WHERE tenant_id = '{a}'"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
    }

    [Fact]
    public async Task ForeignTenantRows_CannotBeInserted()
    {
        var a = Guid.CreateVersion7();
        await using var connection = await pg.App.DataSource.OpenConnectionAsync();
        await using var tx = await connection.BeginTransactionAsync();
        await using (var batch = new NpgsqlBatch(connection, tx))
        {
            batch.BatchCommands.Add(pg.App.ContextCommand(new CriteriaContext(Guid.CreateVersion7(), a, May)));
            await batch.ExecuteNonQueryAsync();
        }
        await using var insert = new NpgsqlCommand(
            $"INSERT INTO keel.number_sequence (tenant_id, entity_id, member, scope, last_value) VALUES ('{Guid.CreateVersion7()}', 'X', 'Y', '', 1)",
            connection, tx);
        var ex = await Assert.ThrowsAsync<PostgresException>(() => insert.ExecuteNonQueryAsync());
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState); // RLS WITH CHECK violation
    }
}
