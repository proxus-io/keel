namespace DemoCenter.Module;

/// <summary>Feature telemetry.alarms: overdue tickets for the business rule (two in Acme, one in Globex). A new ticket may not be due in
/// the past (TicketLogic), so the tickets are created due next week and then moved into the past by an edit, as a user would.</summary>
public sealed class AlarmTicketSeed : IDemoSeed
{
    public string Feature => "telemetry.alarms";
    public int Version => 1;

    public static Guid TicketId(int n) => DemoSeeds.Id("71c00002", n);

    private static readonly (Guid Tenant, int N, string Code, string Title, int DaysOverdue, TicketPriority Priority)[] Tickets =
    [
        (DemoTenants.Acme, 1, "T-101", "Renew the TLS certificate", 3, TicketPriority.High),
        (DemoTenants.Acme, 2, "T-102", "Calibrate the paint oven", 1, TicketPriority.Normal),
        (DemoTenants.Globex, 3, "T-101", "Globex crane inspection", 2, TicketPriority.Critical),
    ];

    public async ValueTask SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(context.Now.UtcDateTime);
        foreach (var tenant in Tickets.Select(t => t.Tenant).Distinct())
        {
            var mine = Tickets.Where(t => t.Tenant == tenant).ToList();
            await using (var session = context.System(tenant, "demo seed overdue tickets"))
            {
                foreach (var (_, n, code, title, _, priority) in mine)
                {
                    var t = context.Create<Ticket>(session, TicketId(n));
                    t.Code = code;
                    t.Title = title;
                    t.DueOn = today.AddDays(7);
                    t.Priority = priority;
                    t.EstimateHours = 4;
                }
                await session.CommitAsync(cancellationToken);
            }
            await using (var session = context.System(tenant, "demo seed overdue tickets (due date passed)"))
            {
                foreach (var (_, n, _, _, overdue, _) in mine)
                    if (await session.GetAsync<Ticket>(TicketId(n), forUpdate: true, cancellationToken) is { } t)
                        t.DueOn = today.AddDays(-overdue);
                await session.CommitAsync(cancellationToken);
            }
        }
    }
}
