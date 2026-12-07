using Keel.Data;
using Keel.Logic;
using Keel.Metadata;

namespace DemoCenter.Module;

/// <summary>Demo data of one feature. Seeds write through system sessions, so logic hooks, validation and audit run.</summary>
public interface IDemoSeed
{
    /// <summary>Catalog id of the feature that owns the data (e.g. <c>start.first-entity</c>).</summary>
    string Feature { get; }
    /// <summary>Bump to re-run the seed on an existing database (it must then tolerate existing rows).</summary>
    int Version { get; }
    ValueTask SeedAsync(DemoSeedContext context, CancellationToken cancellationToken);
}

/// <summary>What a seed may use: system sessions of a tenant and objects with fixed keys (the host supplies both).</summary>
public sealed class DemoSeedContext(Func<Guid, string, IKeelSession> openSystem, Func<IKeelSession, EntityDescriptor, Guid, object> create,
    DateTimeOffset now)
{
    public DateTimeOffset Now { get; } = now;

    /// <summary>A system session in <paramref name="tenant"/>; the reason is logged.</summary>
    public IKeelSession System(Guid tenant, string reason) => openSystem(tenant, reason);

    /// <summary>A new object with a fixed key (catalog entries link to these ids), OnCreated applied.</summary>
    public T Create<T>(IKeelSession session, Guid id) where T : class, IKeelEntity<T> => (T)create(session, T.Descriptor, id);
}

/// <summary>All seeds, registered by hand (no assembly scanning); order matters where seeds reference each other.</summary>
public static class DemoSeeds
{
    public static IReadOnlyList<IDemoSeed> All { get; } =
    [
        new AuthorSeed(),
        new BookSeed(),
        new OrderSeed(),
        new EmployeeSeed(),
        new ContractSeed(),
        new DocumentSeed(),
        new TicketSeed(),
        new LeaveRequestSeed(),
        new ProjectSeed(),
        new LabelSeed(),
        new InvoiceSeed(),
        new QuoteSeed(),
        new ProductSeed(),
        new IssueSeed(),
        new AssetSeed(),
        new MachineSeed(),
        new ProductionCountSeed(),
        new InstrumentSeed(),
        new PriceQuoteSeed(),
        new AlarmTicketSeed(),
        new FleetSeed(),
    ];

    /// <summary>Readable fixed ids: <c>{prefix}-0000-4000-8000-{n:D12}</c>.</summary>
    public static Guid Id(string prefix, int n) => Guid.Parse($"{prefix}-0000-4000-8000-{n:D12}");
}
