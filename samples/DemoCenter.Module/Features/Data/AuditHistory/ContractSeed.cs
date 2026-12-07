namespace DemoCenter.Module;

/// <summary>Six contracts, each changed once after creation so the History tab has two entries.</summary>
public sealed class ContractSeed : IDemoSeed
{
    public string Feature => "data.audit-history";
    public int Version => 1;

    public static Guid ContractId(int n) => DemoSeeds.Id("c0a70000", n);

    public async ValueTask SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        var start = DateOnly.FromDateTime(context.Now.UtcDateTime).AddMonths(-6);
        await using (var session = context.System(DemoTenants.Acme, "demo seed contracts"))
        {
            for (var i = 1; i <= 6; i++)
            {
                var c = context.Create<Contract>(session, ContractId(i));
                c.Title = $"Employment contract {i:00}";
                c.EmployeeId = EmployeeSeed.EmployeeId(i);
                c.Fee = 1_000m * i;
                c.StartsOn = start.AddDays(i * 7);
            }
            await session.CommitAsync(cancellationToken);
        }
        await using (var session = context.System(DemoTenants.Acme, "annual fee review"))
        {
            for (var i = 1; i <= 6; i++)
                if (await session.GetAsync<Contract>(ContractId(i), forUpdate: true, cancellationToken) is { } c) c.Fee += 250m;
            await session.CommitAsync(cancellationToken);
        }
    }
}
