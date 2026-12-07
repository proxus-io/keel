namespace DemoCenter.Module;

/// <summary>
/// The Bursa plant in Acme: two areas, three lines, seven machines in a feed chain across lines and three manuals. Ids
/// fac11170-…-0000000000nn (facilities), 3ac41e00-… (machines), 3a4a1000-… (manuals).
/// </summary>
public sealed class MachineSeed : IDemoSeed
{
    public string Feature => "model.relations";
    public int Version => 1;

    public static Guid FacilityId(int n) => DemoSeeds.Id("fac11170", n);
    public static Guid MachineId(int n) => DemoSeeds.Id("3ac41e00", n);
    public static Guid ManualId(int n) => DemoSeeds.Id("3a4a1000", n);

    /// <summary>(n, name, code, kind, parent n or 0).</summary>
    private static readonly (int N, string Name, string Code, FacilityKind Kind, int Parent)[] Facilities =
    [
        (1, "Bursa Plant", "BRS", FacilityKind.Site, 0),
        (2, "Body Shop", "BRS-BDY", FacilityKind.Area, 1),
        (3, "Line 1", "BRS-L1", FacilityKind.Line, 2),
        (4, "Line 2", "BRS-L2", FacilityKind.Line, 2),
        (5, "Paint Shop", "BRS-PNT", FacilityKind.Area, 1),
        (6, "Paint Line", "BRS-PNT-L1", FacilityKind.Line, 5),
    ];

    /// <summary>(n, name, code, line n, feeds machine n or 0, cost center n or 0).</summary>
    private static readonly (int N, string Name, string Code, int Line, int Feeds, int CostCenter)[] Machines =
    [
        (1, "Press P1", "P1", 3, 2, 2),
        (2, "Welder W1", "W1", 3, 3, 2),
        (3, "Welder W2", "W2", 4, 4, 2),
        (4, "Robot R1", "R1", 4, 5, 2),
        (5, "Paint Robot PR1", "PR1", 6, 6, 5),
        (6, "Oven O1", "O1", 6, 0, 5),
        (7, "Spare Press P2", "P2", 3, 0, 0),
    ];

    private static readonly (int N, string Title, string Revision, int[] Machines)[] Manuals =
    [
        (1, "Press safety manual", "B", [1, 7]),
        (2, "Welding service guide", "C", [2, 3]),
        (3, "Robot programming guide", "A", [4, 5]),
    ];

    public async ValueTask SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        await using (var session = context.System(DemoTenants.Acme, "demo seed relations"))
        {
            foreach (var (n, name, code, kind, parent) in Facilities) // parents first
            {
                var f = context.Create<Facility>(session, FacilityId(n));
                f.Name = name;
                f.Code = code;
                f.Kind = kind;
                f.ParentId = parent == 0 ? null : FacilityId(parent);
            }
            for (var i = Machines.Length - 1; i >= 0; i--) // fed machines first (feeds references them)
            {
                var (n, name, code, line, feeds, costCenter) = Machines[i];
                var m = context.Create<Machine>(session, MachineId(n));
                m.Name = name;
                m.Code = code;
                m.LineId = FacilityId(line);
                m.FeedsId = feeds == 0 ? null : MachineId(feeds);
                m.CostCenterId = costCenter == 0 ? null : FacilityId(costCenter);
            }
            foreach (var (n, title, revision, _) in Manuals)
            {
                var manual = context.Create<MachineManual>(session, ManualId(n));
                manual.Title = title;
                manual.Revision = revision;
            }
            await session.CommitAsync(cancellationToken);
        }
        await using var links = context.System(DemoTenants.Acme, "demo seed machine manuals");
        foreach (var (n, _, _, machines) in Manuals)
            foreach (var m in machines)
                if (await links.GetAsync<Machine>(MachineId(m), cancellationToken: cancellationToken) is { } machine)
                    await links.LinkAsync(machine, Machine.Collections.Manuals, [ManualId(n)], cancellationToken);
        await links.CommitAsync(cancellationToken);
    }
}
