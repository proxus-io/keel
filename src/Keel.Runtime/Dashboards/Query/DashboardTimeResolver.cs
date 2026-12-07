using System.Globalization;
using Keel.Criteria;
using Keel.Runtime.Query;
using Keel.Runtime.Time;

namespace Keel.Runtime.Dashboards.Query;

/// <summary>The resolved half-open range <c>[From, To)</c> of a dashboard or widget and the IANA id of its anchor zone.</summary>
public readonly record struct DashboardRange(DateTimeOffset From, DateTimeOffset To, string Zone)
{
    public TimeSpan Length => To - From;
    public bool IsEmpty => To <= From;

    /// <summary>The previous period of the same length (stat compare).</summary>
    public DashboardRange Previous => new(From - Length, From, Zone);
}

/// <summary>
/// Resolves dashboard time tokens (doc.ts <c>DashboardTime</c>) at <c>now</c> in an anchor zone:
/// <list type="bullet">
/// <item><c>now</c>, <c>now-15m</c>, <c>now+1d</c> — units <c>s m h</c> (exact) and <c>d w M y</c> (local calendar arithmetic in the zone:
/// <c>now-1d</c> is the same wall-clock time yesterday across DST changes);</item>
/// <item>ISO-8601 instants with an offset (<c>2026-12-01T06:00:00Z</c>) or local dates (<c>2026-12-01</c> = local midnight in the zone);</item>
/// <item>period tokens of the criteria language (<c>today</c>, <c>thisWeek</c>, <c>lastQuarter</c>, <c>thisShift</c>, <c>productionDay</c>, ...) —
/// as <c>from</c> the period start (with <c>to</c> omitted: the whole period), as <c>to</c> the period end — through
/// <see cref="PeriodRange"/>, the same cuts the criteria compiler uses (week start of the anchor, work calendar for shifts and production
/// days; no current shift is the empty range).</item>
/// </list>
/// </summary>
public static class DashboardTimeResolver
{
    public const int MaxAmount = 100_000;

    public static DashboardRange Resolve(string from, string? to, DateTimeOffset now, TimeAnchor anchor, WorkCalendar calendar)
    {
        ArgumentNullException.ThrowIfNull(anchor);
        ArgumentNullException.ThrowIfNull(calendar);
        var (start, periodEnd) = Point(from, now, anchor, calendar, "from");
        DateTimeOffset end;
        if (to is null) end = periodEnd ?? now;
        else
        {
            var (toStart, toEnd) = Point(to, now, anchor, calendar, "to");
            end = toEnd ?? toStart;
        }
        if (end < start) throw new KeelQueryException("The time range ends before it starts.");
        return new DashboardRange(start.ToUniversalTime(), end.ToUniversalTime(), anchor.ZoneId);
    }

    /// <summary>A token as an instant; period tokens also give their end.</summary>
    private static (DateTimeOffset At, DateTimeOffset? End) Point(string token, DateTimeOffset now, TimeAnchor anchor, WorkCalendar calendar,
        string name)
    {
        if (token.StartsWith("now", StringComparison.Ordinal)) return (Relative(token, now, anchor.Zone, name), null);
        if (PeriodNode.Parse(token) is { } period && !PeriodNode.TakesDays(period))
        {
            if (PeriodNode.IsCalendar(period))
            {
                var (s, e, _, _) = PeriodRange.CalendarRange(period, new BusinessClock(anchor.Zone, calendar), now);
                return (s, e);
            }
            var (first, last) = PeriodRange.Days(period, 0, anchor, now);
            return (anchor.StartOf(first), anchor.StartOf(last));
        }
        if (token.Length == 10 && DateOnly.TryParseExact(token, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            return (anchor.StartOf(day), null);
        if (token.Contains('T', StringComparison.Ordinal) && HasOffset(token)
            && DateTimeOffset.TryParse(token, CultureInfo.InvariantCulture, DateTimeStyles.None, out var instant))
            return (instant, null);
        throw new KeelQueryException($"Invalid time '{name}': use now, now-15m (s m h d w M y), a period (today, thisShift, ...) or an ISO instant.");
    }

    private static bool HasOffset(string s) =>
        s.EndsWith('Z') || s.EndsWith('z') || (s.Length > 6 && (s[^6] is '+' or '-') && s[^3] == ':');

    /// <summary><c>now</c>, <c>now-Nu</c> or <c>now+Nu</c>.</summary>
    public static DateTimeOffset Relative(string token, DateTimeOffset now, TimeZoneInfo zone, string name = "from")
    {
        if (token == "now") return now;
        var invalid = new KeelQueryException($"Invalid relative time in '{name}' (e.g. now-15m; units s m h d w M y).");
        if (token.Length < 6 || token[3] is not ('-' or '+')) throw invalid;
        var sign = token[3] == '-' ? -1 : 1;
        var unit = token[^1];
        if (!int.TryParse(token.AsSpan(4, token.Length - 5), NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n is < 0 or > MaxAmount)
            throw invalid;
        var amount = sign * n;
        try
        {
            switch (unit)
            {
                case 's': return now.AddSeconds(amount);
                case 'm': return now.AddMinutes(amount);
                case 'h': return now.AddHours(amount);
            }
            var local = TimeZoneInfo.ConvertTime(now, zone).DateTime;
            local = unit switch
            {
                'd' => local.AddDays(amount),
                'w' => local.AddDays(7.0 * amount),
                'M' => local.AddMonths(amount),
                'y' => local.AddYears(amount),
                _ => throw invalid,
            };
            return KeelTimeZones.FromLocal(local, zone);
        }
        catch (ArgumentOutOfRangeException)
        {
            throw invalid;
        }
    }
}
