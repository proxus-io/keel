namespace Keel.Runtime.Time;

/// <summary>One occurrence of a shift: UTC instants <c>[Start, End)</c> and the production date it belongs to (the production day of
/// its start).</summary>
public readonly record struct ShiftOccurrence(string Name, DateTimeOffset Start, DateTimeOffset End, DateOnly ProductionDate)
{
    public TimeSpan Duration => End - Start;
}

/// <summary>
/// A work calendar resolved in one business zone. Wall times are converted per occurrence with the Phase A rules
/// (<see cref="KeelTimeZones.FromLocal"/>): a time in a DST gap moves forward, an ambiguous time takes the earlier instant. Durations are
/// differences of instants, so a 22:00–06:00 night shift lasts 7 h across the spring change and 9 h across the autumn change.
/// <list type="bullet">
/// <item>Production day <c>d</c> = <c>[d + start, d+1 + start)</c> in local wall time (half-open); the production date of an instant is
/// the day whose range contains it.</item>
/// <item>A shift occurs on every local date whose weekday is in its days; it belongs to the production day of its start and is skipped
/// when that production date is not a working day (holiday or non-working weekday).</item>
/// </list>
/// </summary>
public sealed class BusinessClock(TimeZoneInfo zone, WorkCalendar calendar)
{
    /// <summary>Upper bound of <see cref="ShiftsBetween"/> results.</summary>
    public const int MaxShifts = 2000;
    private const int LookBackDays = 31;

    public TimeZoneInfo Zone { get; } = zone ?? throw new ArgumentNullException(nameof(zone));
    public WorkCalendar Calendar { get; } = calendar ?? throw new ArgumentNullException(nameof(calendar));
    public string ZoneId => KeelTimeZones.IdOf(Zone);

    /// <summary>The local calendar date of <paramref name="instant"/>.</summary>
    public DateOnly LocalDate(DateTimeOffset instant) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(instant, Zone).DateTime);

    /// <summary>The UTC instant where production day <paramref name="day"/> starts.</summary>
    public DateTimeOffset ProductionDayStart(DateOnly day) => KeelTimeZones.FromLocal(day.ToDateTime(Calendar.ProductionDayStart), Zone);

    /// <summary>Production day <paramref name="day"/> as instants <c>[start, end)</c> (23 / 25 h across DST changes).</summary>
    public (DateTimeOffset Start, DateTimeOffset End) ProductionDay(DateOnly day) => (ProductionDayStart(day), ProductionDayStart(day.AddDays(1)));

    /// <summary>The production date whose range contains <paramref name="instant"/>.</summary>
    public DateOnly ProductionDate(DateTimeOffset instant)
    {
        var day = LocalDate(instant);
        if (instant < ProductionDayStart(day)) return day.AddDays(-1);
        return instant >= ProductionDayStart(day.AddDays(1)) ? day.AddDays(1) : day;
    }

    /// <summary>True when <paramref name="day"/> (a production date) is a working day.</summary>
    public bool IsWorkingDay(DateOnly day) => Calendar.IsWorkingDay(day);

    /// <summary>The shift occurrences starting on local dates <c>[first, last]</c>, ordered by start then declaration order.</summary>
    public List<ShiftOccurrence> Occurrences(DateOnly first, DateOnly last)
    {
        var list = new List<ShiftOccurrence>();
        if (Calendar.Shifts.Count == 0) return list;
        for (var d = first; d <= last; d = d.AddDays(1))
        {
            foreach (var s in Calendar.Shifts)
            {
                if (!s.Days.Contains(d.DayOfWeek)) continue;
                var start = KeelTimeZones.FromLocal(d.ToDateTime(s.Start), Zone);
                var end = KeelTimeZones.FromLocal((s.CrossesMidnight ? d.AddDays(1) : d).ToDateTime(s.End), Zone);
                if (end <= start) continue; // a shift swallowed by a DST gap
                var production = ProductionDate(start);
                if (!Calendar.IsWorkingDay(production)) continue;
                list.Add(new ShiftOccurrence(s.Name, start, end, production));
            }
        }
        list.Sort(static (a, b) => a.Start.CompareTo(b.Start));
        return list;
    }

    /// <summary>The shift occurrence containing <paramref name="instant"/> (the latest start wins when shifts overlap), or null.</summary>
    public ShiftOccurrence? ShiftAt(DateTimeOffset instant)
    {
        var day = LocalDate(instant);
        ShiftOccurrence? best = null;
        foreach (var o in Occurrences(day.AddDays(-2), day))
            if (o.Start <= instant && instant < o.End && (best is null || o.Start > best.Value.Start)) best = o;
        return best;
    }

    /// <summary>The latest occurrence that ended at or before the start of the current shift (or <paramref name="now"/> between shifts),
    /// looking back at most 31 days; null when there is none.</summary>
    public ShiftOccurrence? LastShift(DateTimeOffset now)
    {
        var reference = ShiftAt(now)?.Start ?? now;
        var day = LocalDate(reference);
        ShiftOccurrence? best = null;
        foreach (var o in Occurrences(day.AddDays(-LookBackDays), day))
            if (o.End <= reference && (best is null || o.Start > best.Value.Start)) best = o;
        return best;
    }

    /// <summary>The occurrences overlapping <c>[from, to)</c>, at most <paramref name="max"/>; <paramref name="truncated"/> when more exist.</summary>
    public List<ShiftOccurrence> ShiftsBetween(DateTimeOffset from, DateTimeOffset to, int max, out bool truncated)
    {
        truncated = false;
        var result = new List<ShiftOccurrence>();
        if (to <= from) return result;
        foreach (var o in Occurrences(LocalDate(from).AddDays(-1), LocalDate(to)))
        {
            if (o.Start >= to || o.End <= from) continue;
            if (result.Count == max)
            {
                truncated = true;
                break;
            }
            result.Add(o);
        }
        return result;
    }
}
