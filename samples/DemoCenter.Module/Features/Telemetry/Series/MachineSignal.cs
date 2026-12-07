using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Keel;

namespace DemoCenter.Module;

#region demo:signal
/// <summary>
/// Signals of the Bursa machines (feature model.relations) and the Berlin and Chicago presses (telemetry.work-calendar) in the long "one row per signal" shape many historians use: the machine,
/// the signal name and the value, every five minutes. ClickHouse keeps them (database <c>demo</c>); the machines bind them as
/// time-series properties by <see cref="MachineId"/> and <see cref="Signal"/> (see <c>MachineSeries.cs</c>).
/// </summary>
[Telemetry(nameof(Timestamp), OrderBy = [nameof(MachineId), nameof(Signal)], TtlDays = 400)]
[BusinessZone(Scope = nameof(MachineId), ScopeEntity = typeof(Machine))]
public sealed partial class MachineSignal
{
    /// <summary>The <see cref="Machine"/> that sent the sample.</summary>
    public Guid MachineId { get; set; }

    /// <summary><c>temperature</c>, <c>vibration</c> or <c>power</c>.</summary>
    [Member(LowCardinality = true)]
    public string Signal { get; set; } = "";

    public double Value { get; set; }

    public DateTimeOffset Timestamp { get; set; }
}
#endregion

/// <summary>
/// Deterministic samples of the seven Bursa machines: a value depends only on the machine, the signal and the five-minute slot, so a
/// re-run produces the same rows. Power is a step signal (a machine runs at 0, 60 or 100 % of its rated power for whole hours).
/// </summary>
public static class MachineSignals
{
    public static readonly TimeSpan Step = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan History = TimeSpan.FromDays(30);
    public static readonly string[] Names = ["temperature", "vibration", "power"];

    /// <summary>(machine n of <see cref="MachineSeed"/>, temperature °C, vibration mm/s, rated power kW).</summary>
    public static readonly (int N, double Temperature, double Vibration, double Power)[] Machines =
    [
        (1, 46, 2.4, 160), (2, 58, 1.1, 45), (3, 61, 1.3, 45), (4, 39, 0.9, 12), (5, 33, 0.7, 9), (6, 182, 0.5, 220), (7, 44, 2.2, 150),
        (8, 47, 2.1, 170), (9, 45, 2.6, 155), // feature telemetry.work-calendar: Berlin press B1, Chicago press C1
    ];

    /// <summary>The samples of every machine and signal in [<paramref name="from"/>, <paramref name="to"/>) on the five-minute grid.</summary>
    public static IEnumerable<MachineSignal> Samples(int machine, DateTimeOffset from, DateTimeOffset to)
    {
        var (n, temperature, vibration, power) = Machines.Single(m => m.N == machine);
        var step = Step.Ticks;
        for (var t = new DateTimeOffset((from.UtcTicks + step - 1) / step * step, TimeSpan.Zero); t < to; t = t.Add(Step))
        {
            var day = (t.UtcDateTime.TimeOfDay.TotalHours - 6) / 24 * 2 * Math.PI;
            var load = Noise(n, t.UtcTicks / TimeSpan.TicksPerHour, 9) switch { < -0.6 => 0.0, < 0.1 => 0.6, _ => 1.0 };
            var id = MachineSeed.MachineId(n);
            yield return Sample(id, "temperature", temperature * (1 + 0.05 * Math.Sin(day)) * (0.8 + 0.2 * load) + Noise(n, t.UtcTicks, 1) * 0.6, t);
            yield return Sample(id, "vibration", vibration * (0.3 + 0.7 * load) * (1 + 0.15 * Math.Abs(Noise(n, t.UtcTicks, 2))), t);
            yield return Sample(id, "power", power * load, t);
        }
    }

    private static MachineSignal Sample(Guid machine, string signal, double value, DateTimeOffset at) =>
        new() { MachineId = machine, Signal = signal, Value = Math.Round(value, 3), Timestamp = at };

    /// <summary>Uniform noise in [-1, 1) from SHA-256 of (machine, slot, channel): stable across runs and platforms.</summary>
    private static double Noise(int machine, long slot, int channel)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes($"{machine}/{slot}/{channel}"), hash);
        return BinaryPrimitives.ReadUInt32LittleEndian(hash) / (double)uint.MaxValue * 2 - 1;
    }
}
