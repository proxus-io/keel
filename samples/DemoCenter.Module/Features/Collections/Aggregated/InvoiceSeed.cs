namespace DemoCenter.Module;

/// <summary>Three invoices with two or three lines each (invoice ids 1a000000-…-000000000001 ..3).</summary>
public sealed class InvoiceSeed : IDemoSeed
{
    public string Feature => "collections.aggregated";
    public int Version => 1;

    public async ValueTask SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(context.Now.UtcDateTime);
        await using var session = context.System(DemoTenants.Acme, "demo seed invoices");
        var line = 0;
        for (var i = 1; i <= 3; i++)
        {
            var invoice = context.Create<Invoice>(session, DemoSeeds.Id("1a000000", i));
            invoice.Number = $"INV-{i:0000}";
            invoice.CustomerId = OrderSeed.CustomerId(DemoTenants.Acme, i);
            invoice.IssuedOn = today.AddDays(-i * 3);
            for (var l = 1; l <= 1 + i % 2 + 1; l++)
            {
                var item = context.Create<InvoiceLine>(session, DemoSeeds.Id("1a100000", ++line));
                item.InvoiceId = invoice.Id;
                item.Description = $"Consulting day {l}";
                item.Quantity = l;
                item.UnitPrice = 650m;
            }
        }
        await session.CommitAsync(cancellationToken);
    }
}
