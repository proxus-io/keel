namespace DemoCenter.Module;

/// <summary>Vehicles and tools of Acme (two of each locked) for logic.controllers.</summary>
public sealed class FleetSeed : IDemoSeed
{
    public string Feature => "logic.controllers";
    public int Version => 1;

    public static Guid VehicleId(int n) => DemoSeeds.Id("7e100000", n);
    public static Guid ToolId(int n) => DemoSeeds.Id("7e200000", n);

    private static readonly (string Plate, string Model, int Mileage, bool Locked)[] Vehicles =
    [
        ("34 ABC 101", "Transit", 42_000, false), ("34 ABC 102", "Sprinter", 118_500, true), ("06 KEL 7", "Doblo", 9_800, false),
        ("35 DMO 35", "Caddy", 77_200, true), ("16 BRS 16", "Partner", 23_400, false),
    ];

    private static readonly (string Name, string Serial, bool Locked)[] Tools =
    [
        ("Torque wrench", "TW-2201", false), ("Thermal camera", "TC-0042", true), ("Pipe bender", "PB-113", false),
        ("Laser level", "LL-900", true), ("Impact driver", "ID-310", false),
    ];

    public async ValueTask SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        await using var session = context.System(DemoTenants.Acme, "demo seed fleet");
        for (var i = 0; i < Vehicles.Length; i++)
        {
            var v = context.Create<Vehicle>(session, VehicleId(i + 1));
            (v.Plate, v.Model, v.Mileage, v.Locked) = Vehicles[i];
        }
        for (var i = 0; i < Tools.Length; i++)
        {
            var t = context.Create<Tool>(session, ToolId(i + 1));
            (t.Name, t.SerialNo, t.Locked) = Tools[i];
        }
        await session.CommitAsync(cancellationToken);
    }
}
