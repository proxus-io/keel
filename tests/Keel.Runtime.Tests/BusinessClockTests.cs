using Keel.Runtime.Telemetry;
using Keel.Runtime.Time;

namespace Keel.Runtime.Tests;

/// <summary>
/// Work calendars in a business zone (<see cref="BusinessClock"/>): production days from 06:00, night shifts across midnight and across
/// DST changes (7 h / 9 h from instants), the gap-forward / overlap-earlier rule for wall times, holidays (one date or yearly), the
/// +14 zone (Kiritimati), the JSON definition and the business bucket grids.
/// </summary>
public sealed class BusinessClockTests
{
    private static readonly TimeZoneInfo Berlin = Zone("Europe/Berlin");
    private static readonly TimeZoneInfo Chicago = Zone("America/Chicago");
    private static readonly TimeZoneInfo Kiritimati = Zone("Pacific/Kiritimati");
    private static readonly HashSet<DayOfWeek> EveryDay = [.. Enum.GetValues<DayOfWeek>()];
    private static readonly HashSet<DayOfWeek> MondayToFriday =
        [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday];

    private static TimeZoneInfo Zone(string id) => KeelTimeZones.Find(id) ?? throw new InvalidOperationException(id);
    private static DateTimeOffset Utc(int y, int m, int d, int h = 0, int min = 0) => new(y, m, d, h, min, 0, TimeSpan.Zero);
    private static DateOnly D(int y, int m, int d) => new(y, m, d);
    private static TimeOnly T(int h, int m = 0) => new(h, m);

    /// <summary>Early 06–14, Late 14–22, Night 22–06 on <paramref name="days"/>; Christmas yearly, 2027-01-01 once.</summary>
    private static WorkCalendar ThreeShift(IReadOnlySet<DayOfWeek>? days = null) => new("ThreeShift", T(6),
        [
            new WorkShift("Early", T(6), T(14), days ?? MondayToFriday),
            new WorkShift("Late", T(14), T(22), days ?? MondayToFriday),
            new WorkShift("Night", T(22), T(6), days ?? MondayToFriday),
        ],
        [new WorkHoliday(D(2026, 12, 25), "Christmas", Yearly: true), new WorkHoliday(D(2027, 1, 1), "New Year 2027", Yearly: false)]);

    [Fact]
    public void ProductionDay_StartsAt0600_LocalWallTime()
    {
        var clock = new BusinessClock(Berlin, ThreeShift());
        // 2026-12-07 05:59 Berlin (CET, +1) = 04:59Z still belongs to the 6th; 06:00 local = 05:00Z starts the 7th.
        Assert.Equal(D(2026, 12, 6), clock.ProductionDate(Utc(2026, 12, 7, 4, 59)));
        Assert.Equal(D(2026, 12, 7), clock.ProductionDate(Utc(2026, 12, 7, 5)));
        Assert.Equal((Utc(2026, 12, 7, 5), Utc(2026, 12, 8, 5)), clock.ProductionDay(D(2026, 12, 7)));
        // Without a calendar the production day is the local calendar day.
        Assert.Equal(D(2026, 12, 7), new BusinessClock(Berlin, WorkCalendar.None).ProductionDate(Utc(2026, 12, 6, 23, 30)));
    }

    [Theory]
    // Berlin: spring forward 2026-03-29 02:00 → 03:00, fall back 2026-10-25 03:00 → 02:00.
    [InlineData("Europe/Berlin", 2026, 3, 28, 7)]
    [InlineData("Europe/Berlin", 2026, 10, 24, 9)]
    [InlineData("Europe/Berlin", 2026, 6, 13, 8)]
    // Chicago: spring forward 2026-03-08 02:00 → 03:00, fall back 2026-11-01 02:00 → 01:00.
    [InlineData("America/Chicago", 2026, 3, 7, 7)]
    [InlineData("America/Chicago", 2026, 10, 31, 9)]
    public void NightShift_AcrossDstChanges_LastsFromInstant(string zone, int y, int m, int d, int hours)
    {
        var clock = new BusinessClock(Zone(zone), ThreeShift(EveryDay));
        var night = clock.Occurrences(D(y, m, d), D(y, m, d)).Single(o => o.Name == "Night");
        Assert.Equal(TimeSpan.FromHours(hours), night.Duration);
        Assert.Equal(D(y, m, d), night.ProductionDate); // the production day of its start (22:00 is after 06:00)
        // The production day containing the change is 23 / 25 hours long.
        var (start, end) = clock.ProductionDay(D(y, m, d));
        Assert.Equal(TimeSpan.FromHours(24 + hours - 8), end - start);
    }

    [Fact]
    public void ShiftAt_FindsTheNightShiftAfterMidnight_AndNothingOnHolidaysOrWeekends()
    {
        var clock = new BusinessClock(Chicago, ThreeShift());
        // Tue 2026-12-08 03:00 Chicago (CST, -6) = 09:00Z: the Night shift that started Mon 22:00 (production date Monday).
        var night = clock.ShiftAt(Utc(2026, 12, 8, 9));
        Assert.Equal("Night", night?.Name);
        Assert.Equal(D(2026, 12, 7), night?.ProductionDate);
        Assert.Equal(Utc(2026, 12, 8, 4), night?.Start);
        Assert.Equal(Utc(2026, 12, 8, 12), night?.End);
        // Christmas (Friday, yearly) has no shifts; the Night shift of Thursday the 24th still runs into the 25th.
        Assert.Null(clock.ShiftAt(Utc(2026, 12, 25, 18)));
        Assert.Equal("Night", clock.ShiftAt(Utc(2026, 12, 25, 10))?.Name);
        Assert.False(clock.IsWorkingDay(D(2028, 12, 25)));             // a Monday: the yearly holiday
        Assert.False(clock.IsWorkingDay(D(2027, 1, 1)));               // one-off holiday
        Assert.True(clock.IsWorkingDay(D(2028, 1, 3)));                // Monday, the one-off is not yearly
        Assert.False(clock.IsWorkingDay(D(2026, 12, 12)));             // Saturday
        Assert.Null(clock.ShiftAt(Utc(2026, 12, 12, 18)));
        Assert.Equal("Christmas", clock.Calendar.HolidayOn(D(2030, 12, 25))?.Name);
    }

    [Fact]
    public void WallTimes_InTheGapMoveForward_AndAmbiguousTimesTakeTheEarlierInstant()
    {
        var calendar = new WorkCalendar("Odd", T(2, 30), [new WorkShift("Small", T(2, 30), T(4), EveryDay)], []);
        var clock = new BusinessClock(Berlin, calendar);
        // 2026-03-29 02:30 does not exist in Berlin: it moves forward to 03:00 CEST = 01:00Z.
        Assert.Equal(Utc(2026, 3, 29, 1), clock.ProductionDayStart(D(2026, 3, 29)));
        Assert.Equal(Utc(2026, 3, 29, 1), clock.Occurrences(D(2026, 3, 29), D(2026, 3, 29)).Single().Start);
        // 2026-10-25 02:30 happens twice: the earlier instant (CEST, +2) = 00:30Z.
        Assert.Equal(Utc(2026, 10, 25, 0, 30), clock.ProductionDayStart(D(2026, 10, 25)));
        Assert.Equal(TimeSpan.FromHours(2.5), clock.Occurrences(D(2026, 10, 25), D(2026, 10, 25)).Single().Duration); // 02:30 CEST → 04:00 CET
    }

    [Fact]
    public void Kiritimati_PlusFourteen_ProductionDayStartsTheDayBeforeInUtc()
    {
        var clock = new BusinessClock(Kiritimati, ThreeShift(EveryDay));
        Assert.Equal(Utc(2026, 12, 6, 16), clock.ProductionDayStart(D(2026, 12, 7)));
        Assert.Equal(D(2026, 12, 7), clock.ProductionDate(Utc(2026, 12, 6, 16)));
        Assert.Equal(D(2026, 12, 6), clock.ProductionDate(Utc(2026, 12, 6, 15, 59)));
        Assert.Equal("Early", clock.ShiftAt(Utc(2026, 12, 6, 17))?.Name);
    }

    [Fact]
    public void LastShift_AndShiftsBetween_FollowTheCalendar()
    {
        var clock = new BusinessClock(Berlin, ThreeShift());
        // Monday 2026-12-07 07:00 CET = 06:00Z: in Early; the last shift is Friday's Night (the weekend has none).
        var last = clock.LastShift(Utc(2026, 12, 7, 6));
        Assert.Equal("Night", last?.Name);
        Assert.Equal(D(2026, 12, 4), last?.ProductionDate);
        var week = clock.ShiftsBetween(Utc(2026, 12, 7, 5), Utc(2026, 12, 14, 5), BusinessClock.MaxShifts, out var truncated);
        Assert.False(truncated);
        Assert.Equal(15, week.Count);
        Assert.Equal(["Early", "Late", "Night"], week.Take(3).Select(s => s.Name));
        Assert.Equal(2, clock.ShiftsBetween(Utc(2026, 12, 7, 5), Utc(2026, 12, 14, 5), 2, out truncated).Count);
        Assert.True(truncated);
    }

    [Fact]
    public void Json_RoundTrips_AndRejectsInvalidDefinitions()
    {
        var calendar = WorkCalendarJson.Parse("ThreeShift", """
            {"productionDayStart":"06:00","shifts":[{"name":"Night","caption":"Night shift","start":"22:00","end":"06:00","days":["mon","fri"]}],
             "holidays":[{"date":"2026-12-25","name":"Christmas","yearly":true}]}
            """);
        Assert.Equal(T(6), calendar.ProductionDayStart);
        Assert.True(calendar.Shifts.Single().CrossesMidnight);
        Assert.Equal([DayOfWeek.Monday, DayOfWeek.Friday], calendar.Shifts.Single().Days.Order());
        var again = WorkCalendarJson.Parse("ThreeShift", WorkCalendarJson.ToJson(calendar));
        Assert.Equal(WorkCalendarJson.ToJson(calendar), WorkCalendarJson.ToJson(again));
        foreach (var bad in new[]
                 {
                     """{"productionDayStart":"25:00"}""",
                     """{"shifts":[{"name":"1st","start":"06:00","end":"14:00","days":["mon"]}]}""",
                     """{"shifts":[{"name":"A","start":"06:00","end":"14:00","days":["monday"]}]}""",
                     """{"holidays":[{"date":"2026-02-30","name":"X"}]}""",
                     """{"unknown":1}""",
                 })
            Assert.ThrowsAny<KeelQueryException>(() => WorkCalendarJson.Parse("X", bad));
    }

    [Fact]
    public void BucketGrids_ProductionDaysAndShifts_InOneZone_AndPerSite()
    {
        var clock = new BusinessClock(Berlin, ThreeShift());
        var days = BucketPlan.Production(Utc(2026, 12, 7, 5), Utc(2026, 12, 9, 5), clock, shifts: false);
        Assert.Equal(BucketKind.Grid, days.Kind);
        Assert.Equal([D(2026, 12, 7), D(2026, 12, 8)], days.Dates!);
        Assert.Equal(0, days.SlotOf(Utc(2026, 12, 7, 5).ToUnixTimeMilliseconds()));
        var shifts = BucketPlan.Production(Utc(2026, 12, 11, 5), Utc(2026, 12, 14, 5), clock, shifts: true); // Fri .. Mon morning
        Assert.Equal(["Early", "Late", "Night"], shifts.Shifts!);
        Assert.Equal(-1, shifts.SlotOf(Utc(2026, 12, 12, 12).ToUnixTimeMilliseconds())); // Saturday: a gap between shifts
        var site = BucketPlan.Site(Utc(2026, 12, 7), Utc(2026, 12, 9), TimeZoneInfo.Utc, BucketPlan.ShiftOrder([ThreeShift()]));
        Assert.True(site.PerSite);
        Assert.Equal(6, site.Count);
        Assert.Equal(["Early", "Late", "Night", "Early", "Late", "Night"], site.Shifts!);
        Assert.Equal(Utc(2026, 12, 5).ToUnixTimeMilliseconds(), site.From.ToUnixTimeMilliseconds()); // read two days around
    }
}
