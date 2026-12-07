namespace DemoCenter.Module;

/// <summary>Four instruments in Acme: calibrated, not calibrated, not checked yet (null) and an inactive one.</summary>
public sealed class InstrumentSeed : IDemoSeed
{
    public string Feature => "ui.editors";
    public int Version => 1;

    public static Guid InstrumentId(int n) => DemoSeeds.Id("ed170000", n);

    private static readonly (string Tag, bool Active, bool? Calibrated, double Temp, int Pressure, decimal Load, decimal Price,
        InstrumentSize Size, InstrumentSignal? Signal, InstrumentKind Kind, string? Color, int Rating)[] Instruments =
    [
        ("PT-101", true, true, 120.5, 16, 42.5m, 1_250.00m, InstrumentSize.Small, InstrumentSignal.Hart, InstrumentKind.Pressure, "#1c7ed6", 4),
        ("TT-202", true, false, 210, 10, 87m, 980.50m, InstrumentSize.Medium, InstrumentSignal.Analog, InstrumentKind.Temperature, "#e8590c", 3),
        ("FT-303", true, null, 80, 40, 12.25m, 4_300.00m, InstrumentSize.Large, null, InstrumentKind.Flow, null, 0),
        ("LT-404", false, true, 60, 6, 0m, 2_100.75m, InstrumentSize.Medium, InstrumentSignal.Fieldbus, InstrumentKind.Level, "#2f9e44", 5),
    ];

    public async ValueTask SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        var today = DateOnly.FromDateTime(context.Now.UtcDateTime);
        await using var session = context.System(DemoTenants.Acme, "demo seed instruments");
        for (var i = 0; i < Instruments.Length; i++)
        {
            var (tag, active, calibrated, temp, pressure, load, price, size, signal, kind, color, rating) = Instruments[i];
            var x = context.Create<Instrument>(session, InstrumentId(i + 1));
            (x.Tag, x.Active, x.Calibrated, x.MaxTemperature, x.MaxPressure, x.Load, x.Price) = (tag, active, calibrated, temp, pressure, load, price);
            (x.Size, x.Signal, x.Kind, x.Color, x.Rating) = (size, signal, kind, color, rating);
            x.InstalledOn = today.AddMonths(-(i + 1) * 5);
            x.NextCalibrationAt = calibrated == true ? context.Now.AddDays(30 * (i + 1)) : null;
        }
        await session.CommitAsync(cancellationToken);
    }
}
