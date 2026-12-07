using Keel.Runtime.Time;

namespace Keel.Runtime.Schedules;

/// <summary>How a schedule repeats (<see cref="Recurrence"/>).</summary>
public enum RecurrenceKind : byte { Daily, Weekdays, Weekly, Monthly, Interval, ProductionDay, ShiftEnd }

/// <summary>
/// A simple, cron-like recurrence: a wall time on every day, on Monday to Friday, on chosen weekdays or on one day of the month
/// (<see cref="Day"/> beyond the month's end = its last day), every <see cref="Minutes"/> minutes, at the start of every production day of a
/// work calendar, or at the end of every (or one named) shift. Wall times are kept as wall times in the explicit IANA <see cref="TimeZone"/>
/// and converted per occurrence with the framework's DST rules (<see cref="KeelTimeZones.FromLocal"/>: a time in a gap moves forward, an
/// ambiguous time takes the earlier instant), so "07:00 plant time" stays 07:00 across DST changes.
/// </summary>
public sealed record Recurrence(RecurrenceKind Kind, TimeOnly Time = default, IReadOnlySet<DayOfWeek>? Days = null, int Day = 0,
    int Minutes = 0, string? TimeZone = null, string? Calendar = null, string? Shift = null, bool WorkingDaysOnly = true)
{
    public const int MinMinutes = 5, MaxMinutes = 1440;
    private const int SearchDays = 400;

    /// <summary>Does this recurrence need a work calendar?</summary>
    public bool UsesCalendar => Kind is RecurrenceKind.ProductionDay or RecurrenceKind.ShiftEnd;

    /// <summary>
    /// The first occurrence strictly after <paramref name="after"/>. <paramref name="zone"/> is the resolved <see cref="TimeZone"/> (ignored
    /// for intervals); <paramref name="calendar"/> the work calendar of production-day and shift recurrences (null = none: production days
    /// start at local midnight, no shifts). Null when nothing occurs within 400 days (e.g. a shift that no longer exists).
    /// </summary>
    public DateTimeOffset? Next(DateTimeOffset after, TimeZoneInfo zone, WorkCalendar? calendar = null)
    {
        ArgumentNullException.ThrowIfNull(zone);
        after = after.ToUniversalTime();
        switch (Kind)
        {
            case RecurrenceKind.Interval:
                {
                    // Aligned on a grid from the Unix epoch, so restarts and nodes agree on the slots.
                    var step = TimeSpan.FromMinutes(Math.Clamp(Minutes, MinMinutes, MaxMinutes)).Ticks;
                    var since = after.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks;
                    return new DateTimeOffset(DateTimeOffset.UnixEpoch.UtcTicks + (since / step + 1) * step, TimeSpan.Zero);
                }
            case RecurrenceKind.ShiftEnd:
                return NextShiftEnd(after, new BusinessClock(zone, calendar ?? WorkCalendar.None));
            case RecurrenceKind.ProductionDay:
                {
                    var clock = new BusinessClock(zone, calendar ?? WorkCalendar.None);
                    var first = clock.LocalDate(after).AddDays(-1);
                    for (var i = 0; i < SearchDays; i++)
                    {
                        var day = first.AddDays(i);
                        if (WorkingDaysOnly && !clock.IsWorkingDay(day)) continue;
                        var start = clock.ProductionDayStart(day);
                        if (start > after) return start;
                    }
                    return null;
                }
            default:
                {
                    var first = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(after, zone).DateTime).AddDays(-1);
                    for (var i = 0; i < SearchDays; i++)
                    {
                        var day = first.AddDays(i);
                        if (!Matches(day)) continue;
                        var at = KeelTimeZones.FromLocal(day.ToDateTime(Time), zone);
                        if (at > after) return at;
                    }
                    return null;
                }
        }
    }

    /// <summary>The next <paramref name="count"/> occurrences after <paramref name="after"/> (the dialog's preview).</summary>
    public List<DateTimeOffset> NextRuns(DateTimeOffset after, TimeZoneInfo zone, WorkCalendar? calendar, int count)
    {
        var runs = new List<DateTimeOffset>(count);
        var at = after;
        while (runs.Count < count && Next(at, zone, calendar) is { } next)
        {
            runs.Add(next);
            at = next;
        }
        return runs;
    }

    /// <summary>Is <paramref name="day"/> a day of a wall-time recurrence?</summary>
    public bool Matches(DateOnly day) => Kind switch
    {
        RecurrenceKind.Daily => true,
        RecurrenceKind.Weekdays => day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday),
        RecurrenceKind.Weekly => Days?.Contains(day.DayOfWeek) == true,
        RecurrenceKind.Monthly => day.Day == Math.Min(Day, DateTime.DaysInMonth(day.Year, day.Month)),
        _ => false,
    };

    private DateTimeOffset? NextShiftEnd(DateTimeOffset after, BusinessClock clock)
    {
        if (clock.Calendar.Shifts.Count == 0) return null;
        var from = clock.LocalDate(after).AddDays(-2);
        for (var window = 0; window < SearchDays / 14; window++)
        {
            var first = from.AddDays(window * 14);
            DateTimeOffset? best = null;
            foreach (var s in clock.Occurrences(first, first.AddDays(13)))
                if ((Shift is null || string.Equals(s.Name, Shift, StringComparison.Ordinal)) && s.End > after && (best is null || s.End < best))
                    best = s.End;
            if (best is not null) return best;
        }
        return null;
    }
}
