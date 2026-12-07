using Keel.Criteria;
using Keel.Metadata;
using Keel.Runtime.Time;

namespace Keel.Runtime.Query;

/// <summary>
/// Resolves a relative period (<see cref="PeriodNode"/>) into the half-open range <c>[Low, High)</c> compared with the member: local dates
/// for Date members, the UTC instants of the local midnights (anchor zone of <see cref="CriteriaContext.Time"/>) for DateTime members.
/// Shared by the SQL compiler, the in-memory evaluator and validation so all three see exactly the same bounds.
/// </summary>
public static class PeriodRange
{
    /// <summary>The bounds for <paramref name="field"/> (a Date or DateTime member; anything else is 400).</summary>
    public static (TypedValue Low, TypedValue High) Resolve(PeriodNode node, ResolvedField field, CriteriaContext context)
    {
        if (node.Problem() is { } problem) throw new KeelQueryException(problem);
        if (PeriodNode.IsCalendar(node.Period)) return Calendar(node, field, context);
        var (start, end) = Days(node.Period, node.Days, context.Time, context.NowUtc);
        return field.DataType switch
        {
            DataType.Date => (TypedValue.Date(start), TypedValue.Date(end)),
            DataType.DateTime => (TypedValue.DateTime(context.Time.StartOf(start)), TypedValue.DateTime(context.Time.StartOf(end))),
            _ => throw new KeelQueryException($"Operator 'inPeriod' is not supported for field '{field.Path}'."),
        };
    }

    /// <summary>
    /// A work-calendar period in the anchor zone with <see cref="CriteriaContext.Calendar"/>: the current / last shift occurrence or the
    /// current / last production day. DateTime members compare instants, Date members production dates. No current shift (between shifts,
    /// on a holiday) is the empty range, which matches nothing.
    /// </summary>
    private static (TypedValue Low, TypedValue High) Calendar(PeriodNode node, ResolvedField field, CriteriaContext context)
    {
        var (start, end, day, days) = CalendarRange(node.Period, new BusinessClock(context.Time.Zone, context.Calendar), context.NowUtc);
        return field.DataType switch
        {
            DataType.Date => (TypedValue.Date(day), TypedValue.Date(day.AddDays(days))),
            DataType.DateTime => (TypedValue.DateTime(start), TypedValue.DateTime(end)),
            _ => throw new KeelQueryException($"Operator 'inPeriod' is not supported for field '{field.Path}'."),
        };
    }

    /// <summary>Instants <c>[Start, End)</c> and production dates <c>[Day, Day + Days)</c> of a calendar period at <paramref name="now"/>.</summary>
    public static (DateTimeOffset Start, DateTimeOffset End, DateOnly Day, int Days) CalendarRange(DatePeriod period, BusinessClock clock,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(clock);
        switch (period)
        {
            case DatePeriod.ProductionDay or DatePeriod.LastProductionDay:
            {
                var day = clock.ProductionDate(now).AddDays(period == DatePeriod.LastProductionDay ? -1 : 0);
                var (start, end) = clock.ProductionDay(day);
                return (start, end, day, 1);
            }
            case DatePeriod.ThisShift or DatePeriod.LastShift:
            {
                var shift = period == DatePeriod.ThisShift ? clock.ShiftAt(now) : clock.LastShift(now);
                return shift is { } s ? (s.Start, s.End, s.ProductionDate, 1) : (now, now, clock.ProductionDate(now), 0);
            }
            default:
                throw new KeelQueryException("Unknown period.");
        }
    }

    /// <summary>The local days <c>[start, end)</c> of <paramref name="period"/> at <paramref name="now"/> in <paramref name="anchor"/>.</summary>
    public static (DateOnly Start, DateOnly End) Days(DatePeriod period, int days, TimeAnchor anchor, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        var today = anchor.LocalDate(now);
        var week = anchor.WeekOf(today);
        var month = new DateOnly(today.Year, today.Month, 1);
        var quarter = new DateOnly(today.Year, (today.Month - 1) / 3 * 3 + 1, 1);
        var year = new DateOnly(today.Year, 1, 1);
        return period switch
        {
            DatePeriod.Today => (today, today.AddDays(1)),
            DatePeriod.Yesterday => (today.AddDays(-1), today),
            DatePeriod.Tomorrow => (today.AddDays(1), today.AddDays(2)),
            DatePeriod.ThisWeek => (week, week.AddDays(7)),
            DatePeriod.LastWeek => (week.AddDays(-7), week),
            DatePeriod.NextWeek => (week.AddDays(7), week.AddDays(14)),
            DatePeriod.ThisMonth => (month, month.AddMonths(1)),
            DatePeriod.LastMonth => (month.AddMonths(-1), month),
            DatePeriod.ThisQuarter => (quarter, quarter.AddMonths(3)),
            DatePeriod.LastQuarter => (quarter.AddMonths(-3), quarter),
            DatePeriod.ThisYear => (year, year.AddYears(1)),
            DatePeriod.LastYear => (year.AddYears(-1), year),
            DatePeriod.LastNDays => (today.AddDays(1 - days), today.AddDays(1)),
            DatePeriod.NextNDays => (today.AddDays(1), today.AddDays(1 + days)),
            DatePeriod.ProductionDay => (today, today.AddDays(1)),
            DatePeriod.LastProductionDay => (today.AddDays(-1), today),
            _ => throw new KeelQueryException("Unknown period."),
        };
    }
}
