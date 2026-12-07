using DemoCenter.Module;

namespace DemoCenter.Tests;

/// <summary>The telemetry.trends readings are deterministic and contain exactly one gap and one anomaly in any 30-day window.</summary>
public sealed class MachineTelemetryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 17, 42, 0, TimeSpan.Zero);

    [Fact]
    public void Readings_AreDeterministic_PerMachineAndMinute()
    {
        var a = MachineTelemetry.Reading(MachineTelemetry.Press, Now);
        var b = MachineTelemetry.Reading(MachineTelemetry.Press, Now);
        Assert.Equal((a.Temperature, a.Pressure, a.Vibration), (b.Temperature, b.Pressure, b.Vibration));
        Assert.NotEqual(a.Temperature, MachineTelemetry.Reading(MachineTelemetry.Press, Now.AddMinutes(1)).Temperature);
        Assert.Equal(MachineTelemetry.Press.AssetId, a.MachineId);
        // Seconds are rounded up to the next whole minute, the end is exclusive.
        Assert.Equal([Now.AddMinutes(1), Now.AddMinutes(2)],
            MachineTelemetry.Readings(MachineTelemetry.Press, Now.AddSeconds(5), Now.AddMinutes(3)).Select(r => r.Timestamp));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(11)]
    [InlineData(29)]
    public void Any30DayWindow_HasOneSixHourGap_AndOneHourOfAnomaly(int shiftDays)
    {
        var to = Now.AddDays(shiftDays);
        var from = to - MachineTelemetry.History;
        var oven = MachineTelemetry.Readings(MachineTelemetry.Oven, from, to).Count();
        var minutes = (int)(to - from).TotalMinutes;
        Assert.Equal(minutes - 6 * 60, oven);
        Assert.Equal(minutes, MachineTelemetry.Readings(MachineTelemetry.Robot, from, to).Count());
        var anomalies = MachineTelemetry.Readings(MachineTelemetry.Robot, from, to).Count(r => MachineTelemetry.IsAnomaly(MachineTelemetry.Robot, r.Timestamp));
        Assert.Equal(60, anomalies);
        var spike = MachineTelemetry.Readings(MachineTelemetry.Robot, from, to).Where(r => MachineTelemetry.IsAnomaly(MachineTelemetry.Robot, r.Timestamp))
            .Average(r => r.Vibration);
        Assert.True(spike > MachineTelemetry.Robot.Vibration * 5, $"spike {spike}");
        Assert.DoesNotContain(MachineTelemetry.All.Where(m => m != MachineTelemetry.Oven),
            m => MachineTelemetry.Readings(m, from, to).Count() != minutes);
    }
}
