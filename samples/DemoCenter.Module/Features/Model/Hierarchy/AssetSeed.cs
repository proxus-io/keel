namespace DemoCenter.Module;

/// <summary>Two plants in Acme (Istanbul is Pelin's, persona "plant"), one terminal in Globex. Ids a55e0000-…-0000000000nn.</summary>
public sealed class AssetSeed : IDemoSeed
{
    public string Feature => "model.hierarchy";
    public int Version => 1;

    public static Guid AssetId(int n) => DemoSeeds.Id("a55e0000", n);

    /// <summary>(n, name, code, kind, parent n or 0).</summary>
    private static readonly (int N, string Name, string Code, AssetKind Kind, int Parent)[] Acme =
    [
        (1, "Istanbul Plant", "IST", AssetKind.Site, 0),
        (2, "Assembly", "IST-ASM", AssetKind.Area, 1),
        (3, "Line 1", "IST-ASM-L1", AssetKind.Line, 2),
        (4, "Press 01", "IST-ASM-L1-P01", AssetKind.Equipment, 3),
        (5, "Robot 07", "IST-ASM-L1-R07", AssetKind.Equipment, 3),
        (6, "Line 2", "IST-ASM-L2", AssetKind.Line, 2),
        (7, "Paint Shop", "IST-PNT", AssetKind.Area, 1),
        (8, "Oven 2", "IST-PNT-O2", AssetKind.Equipment, 7),
        (9, "Izmir Plant", "IZM", AssetKind.Site, 0),
        (10, "Packaging", "IZM-PKG", AssetKind.Area, 9),
        (11, "Line A", "IZM-PKG-LA", AssetKind.Line, 10),
        (12, "Wrapper", "IZM-PKG-LA-W", AssetKind.Equipment, 11),
    ];

    private static readonly (int N, string Name, string Code, AssetKind Kind, int Parent)[] Globex =
    [
        (21, "Rotterdam Terminal", "RTM", AssetKind.Site, 0),
        (22, "Quay 1", "RTM-Q1", AssetKind.Area, 21),
        (23, "Crane Line", "RTM-Q1-CL", AssetKind.Line, 22),
        (24, "Crane 3", "RTM-Q1-CL-C3", AssetKind.Equipment, 23),
    ];

    public async ValueTask SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        await SeedTenantAsync(context, DemoTenants.Acme, Acme, cancellationToken);
        await SeedTenantAsync(context, DemoTenants.Globex, Globex, cancellationToken);
    }

    private static async ValueTask SeedTenantAsync(DemoSeedContext context, Guid tenant,
        (int N, string Name, string Code, AssetKind Kind, int Parent)[] rows, CancellationToken cancellationToken)
    {
        await using var session = context.System(tenant, "demo seed assets");
        foreach (var (n, name, code, kind, parent) in rows) // parents first: one commit writes them in reference order
        {
            var asset = context.Create<Asset>(session, AssetId(n));
            asset.Name = name;
            asset.Code = code;
            asset.Kind = kind;
            asset.ParentId = parent == 0 ? null : AssetId(parent);
            if (n == 1) asset.ResponsibleId = DemoPersonas.Plant.UserId;
        }
        await session.CommitAsync(cancellationToken);
    }
}
