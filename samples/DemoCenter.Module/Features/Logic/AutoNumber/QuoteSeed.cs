namespace DemoCenter.Module;

/// <summary>
/// Quotes in both tenants. The seed sets no numbers: the commit assigns Q-{yyyy}-0001.. per tenant (Acme and Globex both start at
/// 0001). Two Acme quotes are Sent, ready for the Accept transition that numbers the sales order.
/// </summary>
public sealed class QuoteSeed : IDemoSeed
{
    public string Feature => "logic.auto-number";
    public int Version => 1;

    private static readonly string[] AcmeTitles = ["Office chairs", "Warehouse shelving", "Laptop refresh", "Conference room AV"];
    private static readonly string[] GlobexTitles = ["Forklift service", "Safety boots"];

    public async ValueTask SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        await using (var session = context.System(DemoTenants.Acme, "demo seed quotes"))
        {
            for (var i = 1; i <= AcmeTitles.Length; i++)
            {
                var q = context.Create<Quote>(session, DemoSeeds.Id("9a0a0000", i));
                q.Title = AcmeTitles[i - 1];
                q.Amount = 1_250m * i;
                q.Status = i is 2 or 3 ? QuoteStatus.Sent : QuoteStatus.Draft;
            }
            await session.CommitAsync(cancellationToken);
        }
        await using (var session = context.System(DemoTenants.Globex, "demo seed quotes"))
        {
            for (var i = 1; i <= GlobexTitles.Length; i++)
            {
                var q = context.Create<Quote>(session, DemoSeeds.Id("9b0b0000", i));
                q.Title = GlobexTitles[i - 1];
                q.Amount = 800m * i;
            }
            await session.CommitAsync(cancellationToken);
        }
    }
}
