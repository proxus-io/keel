namespace DemoCenter.Module;

/// <summary>Twelve employees in Acme (ids e0000000-…-000000000001 ..12).</summary>
public sealed class EmployeeSeed : IDemoSeed
{
    private static readonly string[] Names =
    [
        "Deniz Kaya", "Elif Demir", "Can Öztürk", "Zeynep Arslan", "Mert Çelik", "Selin Aydın",
        "Burak Şahin", "Ece Yıldız", "Emre Koç", "Nil Aksoy", "Kerem Polat", "Derya Erdem",
    ];
    private static readonly string[] Titles = ["Developer", "Account manager", "Controller", "Planner"];

    public string Feature => "views.layout";
    public int Version => 1;

    public static Guid EmployeeId(int n) => DemoSeeds.Id("e0000000", n);

    public async ValueTask SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        await using var session = context.System(DemoTenants.Acme, "demo seed employees");
        for (var i = 0; i < Names.Length; i++)
        {
            var e = context.Create<Employee>(session, EmployeeId(i + 1));
            e.FullName = Names[i];
            e.Email = $"{Names[i].Split(' ')[0].ToLowerInvariant()}@acme.example";
            e.Phone = $"+90 555 010 {i:00}";
            e.Department = (Department)(i % 4);
            e.JobTitle = Titles[i % 4];
            e.HiredOn = new DateOnly(2018 + i % 7, 1 + i, 1 + i * 2);
            e.Salary = 42_000m + i * 3_500m;
            e.Notes = i % 3 == 0 ? "Mentor for new joiners." : null;
        }
        await session.CommitAsync(cancellationToken);
    }
}
