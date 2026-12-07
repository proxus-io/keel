using Keel.Runtime.Dashboards.Query;
using Keel.Runtime.Time;

namespace Keel.Runtime.Tests.Dashboards;

/// <summary>Dashboard time tokens (<see cref="DashboardTimeResolver"/>): relative, period, business and ISO tokens in the anchor zone, incl. DST.</summary>
public sealed class DashboardTimeTests
{
    private static readonly TimeZoneInfo Berlin = KeelTimeZones.Find("Europe/Berlin")!;
    private static readonly TimeZoneInfo Istanbul = KeelTimeZones.Find("Europe/Istanbul")!;
    private static readonly HashSet<DayOfWeek> EveryDay = [.. Enum.GetValues<DayOfWeek>()];

    private static readonly WorkCalendar ThreeShift = new("ThreeShift", new TimeOnly(6, 0),
    [
        new WorkShift("Early", new TimeOnly(6, 0), new TimeOnly(14, 0), EveryDay),
        new WorkShift("Late", new TimeOnly(14, 0), new TimeOnly(22, 0), EveryDay),
        new WorkShift("Night", new TimeOnly(22, 0), new TimeOnly(6, 0), EveryDay),
    ], []);

    private static DateTimeOffset Utc(int y, int m, int d, int h = 0, int min = 0) => new(y, m, d, h, min, 0, TimeSpan.Zero);

    private static DashboardRange Resolve(string from, string? to, DateTimeOffset now, TimeZoneInfo? zone = null, WorkCalendar? calendar = null,
        DayOfWeek weekStart = DayOfWeek.Monday) =>
        DashboardTimeResolver.Resolve(from, to, now, new TimeAnchor(zone ?? TimeZoneInfo.Utc, weekStart), calendar ?? WorkCalendar.None);

    [Fact]
    public void RelativeTokens_ExactUnitsAndNowAsDefaultEnd()
    {
        var now = Utc(2026, 12, 7, 10, 30);
        var r = Resolve("now-15m", null, now);
        Assert.Equal(Utc(2026, 12, 7, 10, 15), r.From);
        Assert.Equal(now, r.To);
        Assert.Equal(Utc(2026, 12, 7, 4, 30), Resolve("now-6h", "now", now).From);
        Assert.Equal(now.AddSeconds(-30), Resolve("now-30s", null, now).From);
        Assert.Equal(Utc(2026, 12, 7, 11, 30), Resolve("now-1h", "now+1h", now).To);
        Assert.Equal(Utc(2025, 12, 7, 10, 30), Resolve("now-1y", null, now).From);
        Assert.Equal(Utc(2026, 11, 7, 10, 30), Resolve("now-1M", null, now).From);
        Assert.Equal(Utc(2026, 11, 30, 10, 30), Resolve("now-1w", null, now).From);
    }

    [Fact]
    public void DayUnits_KeepTheWallClockAcrossDst()
    {
        // 2026-03-29 02:00 CET → 03:00 CEST. now = 2026-03-30 12:00 local (10:00Z); now-1d = 2026-03-29 12:00 local = 10:00Z (+2) → 23h earlier.
        var now = Utc(2026, 3, 30, 10);
        var r = Resolve("now-1d", null, now, Berlin);
        Assert.Equal(Utc(2026, 3, 29, 10), r.From);
        Assert.Equal(TimeSpan.FromHours(24), r.Length); // both instants are CEST
        var crossing = Resolve("now-2d", null, now, Berlin);
        Assert.Equal(Utc(2026, 3, 28, 11), crossing.From); // 2026-03-28 12:00 CET = 11:00Z: 47 hours
        Assert.Equal(TimeSpan.FromHours(47), crossing.Length);
        Assert.Equal(TimeSpan.FromHours(48), Resolve("now-48h", null, now, Berlin).Length);
    }

    [Fact]
    public void PeriodTokens_AreLocalDaysOfTheAnchor_IncludingDstDays()
    {
        var now = Utc(2026, 12, 7, 10); // Monday
        var today = Resolve("today", null, now, Istanbul);
        Assert.Equal(Utc(2026, 12, 6, 21), today.From); // Istanbul +3
        Assert.Equal(Utc(2026, 12, 7, 21), today.To);
        Assert.Equal("Europe/Istanbul", today.Zone);
        Assert.Equal(Utc(2026, 12, 5, 21), Resolve("yesterday", null, now, Istanbul).From);
        var week = Resolve("thisWeek", null, now, TimeZoneInfo.Utc, weekStart: DayOfWeek.Sunday);
        Assert.Equal(Utc(2026, 12, 6), week.From);
        Assert.Equal(Utc(2026, 12, 13), week.To);
        Assert.Equal((Utc(2026, 11, 1), Utc(2026, 12, 1)), (Resolve("lastMonth", null, now).From, Resolve("lastMonth", null, now).To));
        Assert.Equal((Utc(2026, 10, 1), Utc(2027, 1, 1)), (Resolve("thisQuarter", null, now).From, Resolve("thisQuarter", null, now).To));
        Assert.Equal((Utc(2025, 1, 1), Utc(2026, 1, 1)), (Resolve("lastYear", null, now).From, Resolve("lastYear", null, now).To));
        // The DST day in Berlin is 23 hours long.
        var dstDay = Resolve("today", null, Utc(2026, 3, 29, 12), Berlin);
        Assert.Equal(TimeSpan.FromHours(23), dstDay.Length);
        // from a period, to another: from the first's start to the second's end.
        var span = Resolve("lastWeek", "thisWeek", now);
        Assert.Equal((Utc(2026, 11, 30), Utc(2026, 12, 14)), (span.From, span.To));
    }

    [Fact]
    public void BusinessTokens_FollowTheWorkCalendarInTheZone()
    {
        var now = Utc(2026, 12, 7, 12); // 13:00 Berlin: Early shift
        var shift = Resolve("thisShift", null, now, Berlin, ThreeShift);
        Assert.Equal((Utc(2026, 12, 7, 5), Utc(2026, 12, 7, 13)), (shift.From, shift.To));
        var last = Resolve("lastShift", null, now, Berlin, ThreeShift);
        Assert.Equal((Utc(2026, 12, 6, 21), Utc(2026, 12, 7, 5)), (last.From, last.To)); // Night 22–06
        var day = Resolve("productionDay", null, now, Berlin, ThreeShift);
        Assert.Equal((Utc(2026, 12, 7, 5), Utc(2026, 12, 8, 5)), (day.From, day.To));
        Assert.Equal(Utc(2026, 12, 6, 5), Resolve("lastProductionDay", null, now, Berlin, ThreeShift).From);
        // No shifts: thisShift is the empty range.
        Assert.True(Resolve("thisShift", null, now, Berlin).IsEmpty);
    }

    [Fact]
    public void IsoInstantsAndLocalDates()
    {
        var now = Utc(2026, 12, 7, 10);
        var r = Resolve("2026-12-01T06:00:00Z", "2026-12-01T08:00:00+01:00", now);
        Assert.Equal((Utc(2026, 12, 1, 6), Utc(2026, 12, 1, 7)), (r.From, r.To));
        Assert.Equal(Utc(2026, 11, 30, 21), Resolve("2026-12-01", null, now, Istanbul).From);
        Assert.Equal((Utc(2026, 12, 1, 5), Utc(2026, 12, 1, 6)), (r.Previous.From, r.Previous.To));
        Assert.Equal(r.From, r.Previous.To);
    }

    [Theory]
    [InlineData("later")]
    [InlineData("now-")]
    [InlineData("now-5x")]
    [InlineData("now-999999d")]
    [InlineData("now15m")]
    [InlineData("2026-12-01T06:00:00")] // no offset
    [InlineData("lastNDays")]
    public void InvalidTokens_Are400(string token) =>
        Assert.Throws<KeelQueryException>(() => Resolve(token, null, Utc(2026, 12, 7)));

    [Fact]
    public void ARangeEndingBeforeItStarts_Is400() =>
        Assert.Throws<KeelQueryException>(() => Resolve("now", "now-1h", Utc(2026, 12, 7)));
}
