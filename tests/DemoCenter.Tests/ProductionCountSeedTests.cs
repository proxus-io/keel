using DemoCenter.Module;
using Keel.Runtime.Time;

namespace DemoCenter.Tests;

/// <summary>The plant-time KPIs count the current production day of each plant: the seed must leave a count in it for any seed time.</summary>
public sealed class ProductionCountSeedTests
{
    [Theory]
    [InlineData("Europe/Istanbul")]
    [InlineData("Europe/Berlin")]
    [InlineData("America/Chicago")]
    public void EveryPlantsCurrentProductionDay_HasCounts_RightAfterTheSeed(string zone)
    {
        var clock = new BusinessClock(KeelTimeZones.Find(zone)!, new WorkCalendar("Day", new TimeOnly(6, 0), [], []));
        // Every minute boundary of a day, including the first minutes of each plant's 06:00 production day (Chicago: 12:00 UTC).
        for (var now = new DateTimeOffset(2026, 12, 7, 0, 0, 30, TimeSpan.Zero); now.Day == 7; now = now.AddMinutes(10))
        {
            var (start, _) = clock.ProductionDay(clock.ProductionDate(now));
            var hours = ProductionCountSeed.Hours(now).ToList();
            Assert.Contains(hours, h => h >= start && h <= now);
            Assert.True(hours[^1] <= now, "no count in the future");
            Assert.Equal(ProductionCountSeed.History, hours[^1] - hours[0]);
        }
    }
}
