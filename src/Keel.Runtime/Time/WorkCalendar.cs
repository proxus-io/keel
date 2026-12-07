namespace Keel.Runtime.Time;

/// <summary>A shift of a weekly pattern: wall-clock start and end (end ≤ start crosses midnight) on the weekdays it STARTS.</summary>
public sealed record WorkShift(string Name, TimeOnly Start, TimeOnly End, IReadOnlySet<DayOfWeek> Days, string? Caption = null)
{
    /// <summary>True when the shift ends on the next local day (22:00–06:00; equal start and end is a 24 h shift).</summary>
    public bool CrossesMidnight => End <= Start;
}

/// <summary>A non-working day: one date, or every year on its month and day (<see cref="Yearly"/>; 29 February only in leap years).</summary>
public sealed record WorkHoliday(DateOnly Date, string Name, bool Yearly)
{
    public bool Matches(DateOnly day) => Yearly ? day.Month == Date.Month && day.Day == Date.Day : day == Date;
}

/// <summary>
/// A work calendar (generic, no industry semantics): the local wall time where a production day starts, a weekly shift pattern and
/// holidays. Wall times are interpreted per occurrence in the business zone of the object it applies to (<see cref="BusinessClock"/>).
/// Stored as JSON in <c>keel.work_calendar</c> (<see cref="WorkCalendarJson"/>).
/// </summary>
public sealed record WorkCalendar(string Name, TimeOnly ProductionDayStart, IReadOnlyList<WorkShift> Shifts,
    IReadOnlyList<WorkHoliday> Holidays, IReadOnlySet<DayOfWeek>? WorkingDays = null)
{
    public const int MaxShifts = 12, MaxHolidays = 366, MaxNameLength = 64, MaxCaptionLength = 200;

    private static readonly IReadOnlySet<DayOfWeek> MondayToFriday =
        new HashSet<DayOfWeek> { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday };

    /// <summary>No shifts, production days from local midnight, Monday to Friday (used when no calendar applies).</summary>
    public static WorkCalendar None { get; } = new("", TimeOnly.MinValue, [], []);

    /// <summary>The weekdays that are working days: <see cref="WorkingDays"/>, else the union of the shift days, else Monday to Friday.</summary>
    public IReadOnlySet<DayOfWeek> EffectiveWorkingDays => WorkingDays is { Count: > 0 } days ? days
        : Shifts.Count > 0 ? Shifts.SelectMany(s => s.Days).ToHashSet() : MondayToFriday;

    /// <summary>The holiday on <paramref name="day"/> (a production date), or null.</summary>
    public WorkHoliday? HolidayOn(DateOnly day)
    {
        foreach (var h in Holidays)
            if (h.Matches(day)) return h;
        return null;
    }

    /// <summary>True when <paramref name="day"/> is a working weekday and not a holiday.</summary>
    public bool IsWorkingDay(DateOnly day) => EffectiveWorkingDays.Contains(day.DayOfWeek) && HolidayOn(day) is null;

    /// <summary>The shift named <paramref name="name"/>, or null.</summary>
    public WorkShift? FindShift(string name)
    {
        foreach (var s in Shifts)
            if (string.Equals(s.Name, name, StringComparison.Ordinal)) return s;
        return null;
    }

    /// <summary>Calendar and shift names: a letter, then ASCII letters, digits, <c>_</c> or <c>-</c>; 1–64 characters.</summary>
    public static bool IsValidName(string? name) =>
        name is { Length: > 0 and <= MaxNameLength } && char.IsAsciiLetter(name[0])
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');
}
