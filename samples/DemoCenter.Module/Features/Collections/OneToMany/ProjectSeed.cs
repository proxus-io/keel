namespace DemoCenter.Module;

/// <summary>Four projects with 3–6 tasks each (project ids 90000000-…-000000000001 ..4).</summary>
public sealed class ProjectSeed : IDemoSeed
{
    private static readonly string[] Names = ["Website relaunch", "ERP migration", "Mobile app", "Data warehouse"];

    public string Feature => "collections.one-to-many";
    public int Version => 1;

    public static Guid ProjectId(int n) => DemoSeeds.Id("90000000", n);

    public async ValueTask SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(context.Now.UtcDateTime);
        await using var session = context.System(DemoTenants.Acme, "demo seed projects");
        var task = 0;
        for (var p = 1; p <= Names.Length; p++)
        {
            var project = context.Create<Project>(session, ProjectId(p));
            project.Name = Names[p - 1];
            project.Deadline = today.AddMonths(p);
            project.Description = $"{Names[p - 1]} for Acme.";
            for (var t = 1; t <= 2 + p; t++)
            {
                var item = context.Create<ProjectTask>(session, DemoSeeds.Id("9a000000", ++task));
                item.ProjectId = project.Id;
                item.Title = $"{Names[p - 1]}: step {t}";
                item.Done = t <= p / 2;
                item.DueOn = today.AddDays(t * 7 - 10);
            }
        }
        await session.CommitAsync(cancellationToken);
    }
}
