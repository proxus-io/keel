namespace DemoCenter.Module;

/// <summary>24 tickets in Acme (T-001 .. T-024) and 3 in Globex reusing codes (uniqueness is per tenant).</summary>
public sealed class TicketSeed : IDemoSeed
{
    private static readonly string[] Titles =
    [
        "Login page slow", "Export misses a column", "Typo in invoice footer", "Dark mode contrast", "Crash on empty filter",
        "Add VAT number", "Broken link in help", "Upgrade PostgreSQL",
    ];

    public string Feature => "logic.validation";
    public int Version => 1;

    public static Guid TicketId(int n) => DemoSeeds.Id("71c00000", n);

    public async ValueTask SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(context.Now.UtcDateTime);
        await using (var session = context.System(DemoTenants.Acme, "demo seed tickets"))
        {
            for (var i = 1; i <= 24; i++)
            {
                var t = context.Create<Ticket>(session, TicketId(i));
                t.Code = $"T-{i:000}";
                t.Title = Titles[i % Titles.Length];
                t.Priority = (TicketPriority)(i % 4);
                t.Status = i % 5 == 0 ? TicketStatus.InProgress : TicketStatus.Open;
                t.EstimateHours = 2 + i % 9 * 3;
                t.DueOn = today.AddDays(3 + i);
            }
            await session.CommitAsync(cancellationToken);
        }
        await using (var session = context.System(DemoTenants.Globex, "demo seed tickets"))
        {
            for (var i = 1; i <= 3; i++)
            {
                var t = context.Create<Ticket>(session, DemoSeeds.Id("71c00001", i));
                t.Code = $"T-{i:000}";
                t.Title = $"Globex ticket {i}";
                t.DueOn = today.AddDays(10);
            }
            await session.CommitAsync(cancellationToken);
        }
    }
}
