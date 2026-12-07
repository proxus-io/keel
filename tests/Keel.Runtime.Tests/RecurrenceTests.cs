using System.Text;
using Keel.Runtime.I18n;
using Keel.Runtime.Schedules;
using Keel.Runtime.Time;

namespace Keel.Runtime.Tests;

/// <summary>
/// Schedule recurrences (<see cref="Recurrence.Next"/>): wall times in an IANA zone across DST (a time in the gap moves forward, an
/// ambiguous time takes the earlier instant), weekdays across the weekend, weekly days, the month-end clamp, the epoch-aligned interval
/// grid, production-day starts and shift ends of a work calendar; the strict schedule JSON; reader-specific number and date formatting.
/// </summary>
public sealed class RecurrenceTests
{
    private static readonly TimeZoneInfo Berlin = Zone("Europe/Berlin");
    private static readonly TimeZoneInfo Istanbul = Zone("Europe/Istanbul");
    private static readonly HashSet<DayOfWeek> MondayToFriday =
        [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday];

    private static TimeZoneInfo Zone(string id) => KeelTimeZones.Find(id) ?? throw new InvalidOperationException(id);
    private static DateTimeOffset Utc(int y, int mo, int d, int h = 0, int mi = 0) => new(y, mo, d, h, mi, 0, TimeSpan.Zero);
    private static TimeOnly T(int h, int m = 0) => new(h, m);

    [Fact]
    public void Daily_KeepsTheWallTime_AcrossDst_GapForward_OverlapEarlier()
    {
        var daily = new Recurrence(RecurrenceKind.Daily, T(7));
        Assert.Equal(Utc(2026, 3, 28, 6), daily.Next(Utc(2026, 3, 27, 12), Berlin));      // CET +1
        Assert.Equal(Utc(2026, 3, 29, 5), daily.Next(Utc(2026, 3, 28, 12), Berlin));      // CEST +2: still 07:00 local
        var night = new Recurrence(RecurrenceKind.Daily, T(2, 30));
        Assert.Equal(Utc(2026, 3, 29, 1), night.Next(Utc(2026, 3, 28, 12), Berlin));      // 02:30 does not exist: 03:00 CEST
        Assert.Equal(Utc(2026, 10, 25, 0, 30), night.Next(Utc(2026, 10, 24, 12), Berlin)); // 02:30 twice: the earlier (CEST)
        Assert.Equal(Utc(2026, 10, 26, 1, 30), night.Next(Utc(2026, 10, 25, 0, 30), Berlin)); // never twice in one night
        // Strictly after: an occurrence exactly at "after" is not repeated.
        Assert.Equal(Utc(2026, 3, 29, 5), daily.Next(Utc(2026, 3, 28, 6), Berlin));
    }

    [Fact]
    public void Weekdays_SkipTheWeekend_WeeklyAndMonthly()
    {
        var weekdays = new Recurrence(RecurrenceKind.Weekdays, T(7));
        // Friday 2026-12-04 08:00 Istanbul (+3): the next run is Monday 07:00.
        Assert.Equal(Utc(2026, 12, 7, 4), weekdays.Next(Utc(2026, 12, 4, 5), Istanbul));
        Assert.Equal(Utc(2026, 12, 4, 4), weekdays.Next(Utc(2026, 12, 3, 5), Istanbul));
        var runs = weekdays.NextRuns(Utc(2026, 12, 4, 5), Istanbul, null, 5);
        Assert.Equal([DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday],
            runs.Select(r => TimeZoneInfo.ConvertTime(r, Istanbul).DayOfWeek));

        var weekly = new Recurrence(RecurrenceKind.Weekly, T(9), new HashSet<DayOfWeek> { DayOfWeek.Tuesday, DayOfWeek.Thursday });
        Assert.Equal(Utc(2026, 12, 8, 8), weekly.Next(Utc(2026, 12, 4, 5), Berlin));
        Assert.Equal(Utc(2026, 12, 10, 8), weekly.Next(Utc(2026, 12, 8, 8), Berlin));

        var monthEnd = new Recurrence(RecurrenceKind.Monthly, T(18), Day: 31);
        Assert.Equal(Utc(2027, 2, 28, 17), monthEnd.Next(Utc(2027, 2, 1), Berlin));        // clamped to the last day
        Assert.Equal(Utc(2027, 3, 31, 16), monthEnd.Next(Utc(2027, 3, 1), Berlin));        // CEST since 03-28
        Assert.Equal(Utc(2027, 4, 30, 16), monthEnd.Next(Utc(2027, 3, 31, 16), Berlin));
    }

    [Fact]
    public void Interval_IsAlignedOnAnEpochGrid()
    {
        var every15 = new Recurrence(RecurrenceKind.Interval, Minutes: 15);
        Assert.Equal(Utc(2026, 12, 7, 10, 15), every15.Next(Utc(2026, 12, 7, 10, 7), Berlin));
        Assert.Equal(Utc(2026, 12, 7, 10, 30), every15.Next(Utc(2026, 12, 7, 10, 15), Berlin));
        // Hours of downtime: the next slot after now, once (the runner never replays the missed slots).
        Assert.Equal(Utc(2026, 12, 7, 13, 15), every15.Next(Utc(2026, 12, 7, 13, 1), Berlin));
        Assert.Equal(Utc(2026, 12, 7, 10, 5), new Recurrence(RecurrenceKind.Interval, Minutes: 1).Next(Utc(2026, 12, 7, 10), Berlin)); // clamped to 5
    }

    [Fact]
    public void ProductionDayStart_AndShiftEnd_FollowTheWorkCalendar()
    {
        var calendar = new WorkCalendar("Plant", T(6), [new WorkShift("Early", T(6), T(14), MondayToFriday), new WorkShift("Late", T(14), T(22), MondayToFriday)], []);
        var start = new Recurrence(RecurrenceKind.ProductionDay);
        Assert.Equal(Utc(2026, 12, 7, 5), start.Next(Utc(2026, 12, 4, 10), Berlin, calendar));      // Friday ⇒ Monday 06:00
        Assert.Equal(Utc(2026, 12, 5, 5), (start with { WorkingDaysOnly = false }).Next(Utc(2026, 12, 4, 10), Berlin, calendar));
        var anyShift = new Recurrence(RecurrenceKind.ShiftEnd);
        Assert.Equal(Utc(2026, 12, 7, 13), anyShift.Next(Utc(2026, 12, 7, 5), Berlin, calendar));
        Assert.Equal(Utc(2026, 12, 7, 21), (anyShift with { Shift = "Late" }).Next(Utc(2026, 12, 7, 5), Berlin, calendar));
        Assert.Null((anyShift with { Shift = "Gone" }).Next(Utc(2026, 12, 7, 5), Berlin, calendar));
        Assert.True(start.UsesCalendar);
        Assert.False(new Recurrence(RecurrenceKind.Daily, T(7)).UsesCalendar);
    }

    private static ScheduleInput Parse(string json, int maxRecipients = 3) => ScheduleJson.ParseInput(Encoding.UTF8.GetBytes(json), maxRecipients);

    private static string Field(string json) => Assert.Throws<KeelQueryException>(() => Parse(json)).Field ?? "";

    [Fact]
    public void ScheduleJson_IsStrict_AndRoundTrips()
    {
        var input = Parse("""{"kind":"report","name":" Orders ","source":{"type":"export","entity":"Demo.Order","query":{"take":5}},"recurrence":{"type":"weekly","time":"07:30","days":["mon","fri"],"timeZone":"Europe/Istanbul"}}""");
        Assert.Equal(("Orders", "xlsx", ScheduleSourceType.Export, "Europe/Istanbul", T(7, 30)),
            (input.Name, input.Format, input.Source.Type, input.Recurrence.TimeZone, input.Recurrence.Time));
        Assert.Equal(new HashSet<DayOfWeek> { DayOfWeek.Monday, DayOfWeek.Friday }, input.Recurrence.Days);
        Assert.True(input.Email);
        var again = ScheduleJson.ParseRecurrence(ScheduleJson.ToJson(w => ScheduleJson.WriteRecurrence(w, input.Recurrence)));
        Assert.Equal((input.Recurrence.Kind, input.Recurrence.Time, input.Recurrence.TimeZone), (again.Kind, again.Time, again.TimeZone));
        Assert.True(input.Recurrence.Days!.SetEquals(again.Days!));

        const string ok = """{"kind":"report","name":"n","source":{"type":"export","entity":"E"},"recurrence":{"type":"daily","time":"07:00"}}""";
        Parse(ok);
        Assert.Equal("recurrence.time", Field(ok.Replace("07:00", "7am")));
        Assert.Equal("recurrence.type", Field(ok.Replace("daily", "hourly")));
        Assert.StartsWith("recurrence", Field(ok.Replace("\"time\":\"07:00\"", "\"time\":\"07:00\",\"timeZone\":\"Mars/Base\"")));
        Assert.StartsWith("recurrence", Field(ok.Replace("\"time\":\"07:00\"", "\"time\":\"07:00\",\"cron\":\"* * *\"")));
        Assert.Equal("name", Field(ok.Replace("\"name\":\"n\"", "\"name\":\"\"")));
        Assert.Equal("source", Field(ok.Replace("\"report\"", "\"subscription\"")));                       // exports are reports
        Assert.Equal("format", Field(ok.Replace("\"recurrence\"", "\"format\":\"pdf\",\"recurrence\"")));
        Assert.Equal("recipients", Field(ok.Replace("\"recurrence\"", "\"recipients\":[\"" + string.Join("\",\"", Enumerable.Range(0, 4).Select(_ => Guid.NewGuid())) + "\"],\"recurrence\"")));
        Assert.Equal("recurrence.minutes", Field(ok.Replace("{\"type\":\"daily\",\"time\":\"07:00\"}", "{\"type\":\"interval\",\"minutes\":2}")));
        Assert.Equal("recurrence.days", Field(ok.Replace("{\"type\":\"daily\",\"time\":\"07:00\"}", "{\"type\":\"weekly\",\"time\":\"07:00\",\"days\":[]}")));
    }

    [Fact]
    public void ReaderFormat_UsesTheReadersLocale_AndZone()
    {
        var at = Utc(2026, 12, 7, 4, 5);
        var turkish = new ReaderFormat("tr-TR", Istanbul);
        Assert.Equal("1.234,5", turkish.Number(1234.5));
        Assert.Equal("07.12.2026 07:05", turkish.DateTime(at));
        var us = new ReaderFormat("en-US", Zone("America/Chicago"));
        Assert.Equal("1,234.5", us.Number(1234.5));
        Assert.Equal("12/06/2026 10:05 PM", us.DateTime(at));
        Assert.Equal("2026-12-07 04:05", ReaderFormat.Invariant.DateTime(at));
        Assert.Equal("3", ReaderFormat.Invariant.Number(2.6, 0));
    }
}
