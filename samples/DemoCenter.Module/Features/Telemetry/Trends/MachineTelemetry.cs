using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace DemoCenter.Module;

#region demo:generator
/// <summary>
/// Deterministic machine readings (one per machine and minute): the value of a minute depends only on the machine and the minute, so
/// re-running the seed, catching up later or seeding another database produces the same series. Two events are placed on a fixed
/// 30-day cycle (so exactly one of each falls into any 30-day window):
/// <list type="bullet">
/// <item>a gap: Oven 2 sends nothing for six hours (day 27 of the cycle, 02:00–08:00 UTC) — the chart leaves the buckets empty;</item>
/// <item>an anomaly: Robot 07 vibrates hard for an hour (day 12 of the cycle, 13:00–14:00 UTC), temperature follows.</item>
/// </list>
/// </summary>
public static class MachineTelemetry
{
    /// <summary>A machine: the asset it belongs to, its tenant and the baselines of its readings.</summary>
    public sealed record MachineInfo(Guid Tenant, Guid AssetId, string Code, double Temperature, double Pressure, double Vibration);

    public static readonly MachineInfo Press = new(DemoTenants.Acme, AssetSeed.AssetId(4), "IST-ASM-L1-P01", 48, 180, 2.0);
    public static readonly MachineInfo Robot = new(DemoTenants.Acme, AssetSeed.AssetId(5), "IST-ASM-L1-R07", 41, 6, 1.2);
    public static readonly MachineInfo Oven = new(DemoTenants.Acme, AssetSeed.AssetId(8), "IST-PNT-O2", 182, 1.1, 0.6);
    /// <summary>In the Izmir plant: outside persona "plant"'s scope, and its readings are hidden from that role (object permission).</summary>
    public static readonly MachineInfo Wrapper = new(DemoTenants.Acme, AssetSeed.AssetId(12), "IZM-PKG-LA-W", 35, 4.5, 3.1);
    public static readonly MachineInfo Crane = new(DemoTenants.Globex, AssetSeed.AssetId(24), "RTM-Q1-CL-C3", 29, 210, 4.4);

    public static IReadOnlyList<MachineInfo> All { get; } = [Press, Robot, Oven, Wrapper, Crane];

    /// <summary>Readings are kept this long back from "now".</summary>
    public static readonly TimeSpan History = TimeSpan.FromDays(30);

    private static readonly DateTimeOffset CycleStart = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Day of the 30-day cycle (0..29) of <paramref name="at"/>.</summary>
    public static int CycleDay(DateTimeOffset at) => (int)((at - CycleStart).Ticks / TimeSpan.TicksPerDay % 30);

    public static bool IsGap(MachineInfo machine, DateTimeOffset at) =>
        machine == Oven && CycleDay(at) == 27 && at.UtcDateTime.Hour is >= 2 and < 8;

    public static bool IsAnomaly(MachineInfo machine, DateTimeOffset at) =>
        machine == Robot && CycleDay(at) == 12 && at.UtcDateTime.Hour == 13;

    /// <summary>The readings of <paramref name="machine"/> for every whole minute in [<paramref name="from"/>, <paramref name="to"/>).</summary>
    public static IEnumerable<MachineReading> Readings(MachineInfo machine, DateTimeOffset from, DateTimeOffset to)
    {
        var minute = TimeSpan.TicksPerMinute;
        for (var t = new DateTimeOffset((from.UtcTicks + minute - 1) / minute * minute, TimeSpan.Zero); t < to; t = t.AddMinutes(1))
        {
            if (IsGap(machine, t)) continue;
            yield return Reading(machine, t);
        }
    }

    /// <summary>The reading of one minute: a daily cycle, a slow weekly drift and noise from a hash of (machine, minute).</summary>
    public static MachineReading Reading(MachineInfo machine, DateTimeOffset at)
    {
        var day = (at.UtcDateTime.TimeOfDay.TotalHours - 6) / 24 * 2 * Math.PI;   // warmest mid-afternoon
        var week = (at - CycleStart).TotalDays / 7 * 2 * Math.PI;
        var spike = IsAnomaly(machine, at) ? 1 : 0;
        return new MachineReading
        {
            MachineId = machine.AssetId,
            Machine = machine.Code,
            Temperature = Round(machine.Temperature * (1 + 0.04 * Math.Sin(day) + 0.02 * Math.Sin(week)) + Noise(machine, at, 1) * 0.8 + spike * 9),
            Pressure = Round(machine.Pressure * (1 + 0.03 * Math.Sin(day + 1)) + Noise(machine, at, 2) * machine.Pressure * 0.01),
            Vibration = Round(machine.Vibration * (1 + 0.1 * Math.Abs(Noise(machine, at, 3))) + spike * machine.Vibration * 6),
            Timestamp = at,
        };
    }

    private static double Round(double v) => Math.Round(v, 3);

    /// <summary>Uniform noise in [-1, 1) from SHA-256 of (machine, minute, channel): stable across runs and platforms.</summary>
    private static double Noise(MachineInfo machine, DateTimeOffset at, int channel)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes($"{machine.AssetId:N}/{at.UtcTicks / TimeSpan.TicksPerMinute}/{channel}"), hash);
        return BinaryPrimitives.ReadUInt32LittleEndian(hash) / (double)uint.MaxValue * 2 - 1;
    }
}
#endregion
