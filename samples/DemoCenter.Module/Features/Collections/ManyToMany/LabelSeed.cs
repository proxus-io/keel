namespace DemoCenter.Module;

/// <summary>Five labels; projects 1 and 2 get two of them.</summary>
public sealed class LabelSeed : IDemoSeed
{
    private static readonly (string Name, string Color)[] Labels = [("urgent", "red"), ("customer", "blue"), ("internal", "gray"), ("q1", "green"), ("risk", "orange")];

    public string Feature => "collections.many-to-many";
    public int Version => 1;

    public async ValueTask SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        await using var session = context.System(DemoTenants.Acme, "demo seed labels");
        for (var i = 0; i < Labels.Length; i++)
        {
            var label = context.Create<Label>(session, DemoSeeds.Id("1abe1000", i + 1));
            label.Name = Labels[i].Name;
            label.Color = Labels[i].Color;
        }
        await session.CommitAsync(cancellationToken);
        await using var links = context.System(DemoTenants.Acme, "demo seed project labels");
        if (await links.GetAsync<Project>(ProjectSeed.ProjectId(1), cancellationToken: cancellationToken) is { } p1)
            await links.LinkAsync(p1, Project.Collections.Labels, [DemoSeeds.Id("1abe1000", 1), DemoSeeds.Id("1abe1000", 2)], cancellationToken);
        if (await links.GetAsync<Project>(ProjectSeed.ProjectId(2), cancellationToken: cancellationToken) is { } p2)
            await links.LinkAsync(p2, Project.Collections.Labels, [DemoSeeds.Id("1abe1000", 3), DemoSeeds.Id("1abe1000", 5)], cancellationToken);
        await links.CommitAsync(cancellationToken);
    }
}
