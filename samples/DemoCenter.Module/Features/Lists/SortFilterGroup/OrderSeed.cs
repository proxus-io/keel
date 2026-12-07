namespace DemoCenter.Module;

/// <summary>40 customers and 2,000 orders in Acme, 12 customers and 60 orders in Globex (deterministic values).</summary>
public sealed class OrderSeed : IDemoSeed
{
    public const int AcmeOrders = 2_000;
    private static readonly string[] Cities = ["Istanbul", "Ankara", "Izmir", "Berlin", "Amsterdam", "Lyon"];

    public string Feature => "lists.sort-filter-group";
    public int Version => 1;

    public static Guid CustomerId(Guid tenant, int n) => DemoSeeds.Id(tenant == DemoTenants.Acme ? "c0000000" : "c0000001", n);

    public async ValueTask SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        await SeedTenantAsync(context, DemoTenants.Acme, "Acme", 40, AcmeOrders, cancellationToken);
        await SeedTenantAsync(context, DemoTenants.Globex, "Globex", 12, 60, cancellationToken);
    }

    private static async ValueTask SeedTenantAsync(DemoSeedContext context, Guid tenant, string name, int customers, int orders,
        CancellationToken cancellationToken)
    {
        await using (var session = context.System(tenant, "demo seed customers"))
        {
            for (var i = 1; i <= customers; i++)
            {
                var c = context.Create<Customer>(session, CustomerId(tenant, i));
                c.Name = $"{name} customer {i:00}";
                c.City = Cities[i % Cities.Length];
                c.TaxNumber = $"TR{1_000_000 + i * 7919}";
            }
            await session.CommitAsync(cancellationToken);
        }
        var random = new Random(customers * 31 + orders);
        var today = DateOnly.FromDateTime(context.Now.UtcDateTime);
        const int batch = 500;
        for (var start = 1; start <= orders; start += batch)
        {
            await using var session = context.System(tenant, "demo seed orders");
            for (var i = start; i < start + batch && i <= orders; i++)
            {
                var o = context.Create<Order>(session, DemoSeeds.Id(tenant == DemoTenants.Acme ? "0d000000" : "0d000001", i));
                o.Number = $"{name[0]}-{i:00000}";
                o.CustomerId = CustomerId(tenant, 1 + random.Next(customers));
                o.Status = (OrderStatus)(random.Next(10) switch { < 3 => 0, < 6 => 1, < 9 => 2, _ => 3 });
                o.Region = (SalesRegion)random.Next(4);
                o.Total = Math.Round((decimal)(random.NextDouble() * 5_000 + 20), 2);
                o.OrderedOn = today.AddDays(-random.Next(365));
            }
            await session.CommitAsync(cancellationToken);
        }
    }
}
