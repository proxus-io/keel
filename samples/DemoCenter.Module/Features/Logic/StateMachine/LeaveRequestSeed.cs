namespace DemoCenter.Module;

/// <summary>Six leave requests in Draft (seeds set no state: the machine's initial state applies).</summary>
public sealed class LeaveRequestSeed : IDemoSeed
{
    public string Feature => "logic.state-machine";
    public int Version => 1;

    public async ValueTask SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(context.Now.UtcDateTime);
        await using var session = context.System(DemoTenants.Acme, "demo seed leave requests");
        for (var i = 1; i <= 6; i++)
        {
            var r = context.Create<LeaveRequest>(session, DemoSeeds.Id("1ea00000", i));
            r.Title = $"Summer holiday {i}";
            r.EmployeeId = EmployeeSeed.EmployeeId(i);
            r.FromDate = today.AddDays(14 * i);
            r.Days = i == 6 ? 0 : 3 + i;
        }
        await session.CommitAsync(cancellationToken);
    }
}
