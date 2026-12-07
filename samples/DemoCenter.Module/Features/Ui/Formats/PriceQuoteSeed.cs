namespace DemoCenter.Module;

/// <summary>Four quotes in Acme, one per currency (EUR, USD, TRY, JPY: JPY has no minor unit).</summary>
public sealed class PriceQuoteSeed : IDemoSeed
{
    public string Feature => "ui.formats";
    public int Version => 1;

    public static Guid QuoteId(int n) => DemoSeeds.Id("f0a40000", n);

    private static readonly (string Item, string Currency, decimal Amount, decimal Fee, double Weight, double Temp)[] Quotes =
    [
        ("Pressure transmitter", "EUR", 1_250.50m, 25m, 1.8, 20),
        ("Flow meter", "USD", 4_300.00m, 40m, 12.5, 25),
        ("Control valve", "TRY", 98_750.75m, 15m, 23.4, -5),
        ("Temperature probe", "JPY", 182_000m, 10m, 0.35, 4),
    ];

    public async ValueTask SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        await using var session = context.System(DemoTenants.Acme, "demo seed price quotes");
        for (var i = 0; i < Quotes.Length; i++)
        {
            var (item, currency, amount, fee, weight, temp) = Quotes[i];
            var q = context.Create<PriceQuote>(session, QuoteId(i + 1));
            (q.Item, q.CurrencyCode, q.Amount, q.Fee, q.Weight, q.StorageTemperature) = (item, currency, amount, fee, weight, temp);
        }
        await session.CommitAsync(cancellationToken);
    }
}
