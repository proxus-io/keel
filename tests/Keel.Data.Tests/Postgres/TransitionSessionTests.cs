using Keel.Data.Postgres;
using Keel.Security;

namespace Keel.Data.Tests.Postgres;

/// <summary>
/// The session side of state machines: the state member is not writable for callers, a transition grants exactly its target state
/// (<see cref="KeelSession.AllowTransition"/>), and new objects start in the initial state although the member is not creatable.
/// </summary>
public sealed class TransitionSessionTests(PostgresFixture pg)
{
    private const string Machine = "Inventory.PurchaseOrder.StateMachine.Status";
    private static TransitionDescriptor Transition(string name) => Registry.FindAction(Machine + "." + name)!.Transition!;

    private static KeelSession Manager(PostgresExecutor executor, Guid tenant) =>
        KeelSession.Open(executor, new CurrentUser(Guid.CreateVersion7(), tenant, "manager", [SampleRoles.Manager]),
            Engine.For([SampleRoles.Manager]), DateTimeOffset.UtcNow);

    private async Task<Guid> CreateOrderAsync(Guid tenant)
    {
        Guid supplier;
        await using (var system = KeelSession.CreateSystem(pg.Executor, tenant, "test", DateTimeOffset.UtcNow))
        {
            var s = system.Create<Supplier>();
            s.Name = "Acme";
            supplier = s.Id;
            await system.CommitAsync();
        }
        await using var session = Manager(pg.Executor, tenant);
        var order = session.Create<PurchaseOrder>();
        order.SupplierId = supplier;
        await session.CommitAsync();
        return order.Id;
    }

    private async Task<string> StatusAsync(Guid tenant, Guid id) =>
        (await pg.AdminQueryAsync($"SELECT status::text FROM inventory.purchase_order WHERE tenant_id = '{tenant}' AND id = '{id}'")).Single();

    [Fact]
    public async Task Create_WritesTheInitialState_ThoughTheMemberIsNotCreatable()
    {
        var status = PurchaseOrder.Descriptor.FindMember(PurchaseOrder.Fields.Status)!.Index;
        Assert.False(Engine.For([SampleRoles.Manager]).For(PurchaseOrder.Descriptor).CanCreateMember(status));
        var tenant = Guid.CreateVersion7();
        var id = await CreateOrderAsync(tenant);
        Assert.Equal("0", await StatusAsync(tenant, id));
    }

    [Fact]
    public async Task GrantedTransition_IsTrusted_OtherValuesAre403()
    {
        var tenant = Guid.CreateVersion7();
        var id = await CreateOrderAsync(tenant);

        // Direct write without a grant: a caller change of a non-writable member.
        await using (var session = Manager(pg.Executor, tenant))
        {
            var order = (await session.GetAsync<PurchaseOrder>(id, forUpdate: true))!;
            order.Status = PurchaseOrderStatus.Ordered;
            var ex = await Assert.ThrowsAsync<KeelForbiddenException>(async () => await session.CommitAsync());
            Assert.Equal(Keel.Runtime.I18n.MessageCodes.ForbiddenMember, ex.Code);
        }
        Assert.Equal("0", await StatusAsync(tenant, id));

        // Granted Ordered, but the code moved it to Received: not the granted value ⇒ 403, nothing stored.
        await using (var session = Manager(pg.Executor, tenant))
        {
            var order = (await session.GetAsync<PurchaseOrder>(id, forUpdate: true))!;
            session.AllowTransition(session.Entry(order), Transition("Order"));
            order.Status = PurchaseOrderStatus.Received;
            await Assert.ThrowsAsync<KeelForbiddenException>(async () => await session.CommitAsync());
        }
        Assert.Equal("0", await StatusAsync(tenant, id));

        // Granted and matching: trusted.
        await using (var session = Manager(pg.Executor, tenant))
        {
            var order = (await session.GetAsync<PurchaseOrder>(id, forUpdate: true))!;
            session.AllowTransition(session.Entry(order), Transition("Order"));
            order.Status = PurchaseOrderStatus.Ordered;
            order.Note = "placed";
            await session.CommitAsync();
        }
        Assert.Equal("1", await StatusAsync(tenant, id));

        // A grant belongs to its entity.
        await using (var session = Manager(pg.Executor, tenant))
        {
            var supplier = session.Create<Supplier>();
            supplier.Name = "Other";
            Assert.Throws<ArgumentException>(() => session.AllowTransition(session.Entry(supplier), Transition("Receive")));
        }
    }
}
