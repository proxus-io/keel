using Keel.Runtime.Time;

namespace Keel.Runtime.Telemetry;

/// <summary>
/// Business buckets (README "Business time zones and work calendars"): <c>productionDay</c> and <c>shift</c> grids of one
/// <see cref="BusinessClock"/> (<see cref="BucketKind.Grid"/>: instant ranges, rows between shifts belong to no bucket), and per-site grids
/// (<see cref="BucketKind.SiteDay"/> / <see cref="BucketKind.SiteShift"/>) keyed by the production date and shift stored with each row,
/// so plants in different zones line up by their own production day.
/// </summary>
public sealed partial class BucketPlan
{
    private const long DayMs = 86_400_000, ShiftMs = 28_800_000;

    /// <summary><see cref="BucketKind.Grid"/>: the exclusive end of each bucket (shifts may leave gaps).</summary>
    public long[]? Ends { get; private init; }
    /// <summary>Business buckets: the production date of each bucket.</summary>
    public DateOnly[]? Dates { get; private init; }
    /// <summary>Shift buckets: the shift name of each bucket.</summary>
    public string[]? Shifts { get; private init; }
    /// <summary>Per-site grids: the shift names in slot order within a date.</summary>
    public string[]? ShiftNames { get; private init; }
    /// <summary>Per-site grid: no single zone (the response's <c>timeZone</c> is null).</summary>
    public bool PerSite => Kind is BucketKind.SiteDay or BucketKind.SiteShift;
    /// <summary>The zone mode the grid was cut for (echoed in the response).</summary>
    public string? ZoneMode { get; private set; }
    private long? QueryFrom { get; init; }
    private long? QueryTo { get; init; }

    /// <summary>The grid of a request: business buckets through <see cref="SeriesRequest.Clock"/> / <see cref="SeriesRequest.PerSite"/>,
    /// else <see cref="Create"/>.</summary>
    public static BucketPlan For(SeriesRequest request, string bucket, DateTimeOffset from, DateTimeOffset to, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(request);
        var shifts = bucket == SeriesBuckets.Shift;
        var plan = !SeriesBuckets.IsBusiness(bucket) ? Create(from, to, bucket, zone, request.WeekStart ?? DayOfWeek.Monday)
            : request.PerSite is { } names ? Site(from, to, zone, shifts ? names : null)
            : Production(from, to, request.Clock ?? new BusinessClock(zone, WorkCalendar.None), shifts);
        plan.ZoneMode = request.ZoneMode;
        return plan;
    }

    /// <summary>Production days (or shift occurrences) of <paramref name="clock"/> overlapping [<paramref name="from"/>, <paramref name="to"/>).</summary>
    public static BucketPlan Production(DateTimeOffset from, DateTimeOffset to, BusinessClock clock, bool shifts)
    {
        ArgumentNullException.ThrowIfNull(clock);
        var starts = new List<long>();
        var ends = new List<long>();
        var dates = new List<DateOnly>();
        var names = new List<string>();
        if (shifts)
        {
            foreach (var s in clock.ShiftsBetween(from, to, SeriesRequest.MaxBuckets + 1, out _))
            {
                if (starts.Count == SeriesRequest.MaxBuckets) throw TooMany();
                starts.Add(s.Start.ToUnixTimeMilliseconds());
                ends.Add(s.End.ToUnixTimeMilliseconds());
                dates.Add(s.ProductionDate);
                names.Add(s.Name);
            }
        }
        else
        {
            for (var day = clock.ProductionDate(from); ; day = day.AddDays(1))
            {
                var (start, end) = clock.ProductionDay(day);
                if (start >= to) break;
                if (starts.Count == SeriesRequest.MaxBuckets) throw TooMany();
                starts.Add(start.ToUnixTimeMilliseconds());
                ends.Add(end.ToUnixTimeMilliseconds());
                dates.Add(day);
            }
        }
        var bucket = shifts ? SeriesBuckets.Shift : SeriesBuckets.ProductionDay;
        var last = ends.Count > 0 ? ends[^1] : to.ToUnixTimeMilliseconds();
        return new BucketPlan(bucket, BucketKind.Grid, shifts ? ShiftMs : DayMs, [.. starts], last, clock.Zone, dates.Count > 0 ? dates[0] : default,
            0, DayOfWeek.Monday)
        {
            Ends = [.. ends], Dates = [.. dates], Shifts = shifts ? [.. names] : null,
            QueryFrom = starts.Count > 0 ? null : from.ToUnixTimeMilliseconds(),
        };
    }

    /// <summary>
    /// Per-site production dates (and shifts) from the local date of <paramref name="from"/> to that of <paramref name="to"/> in
    /// <paramref name="reference"/> (the organization zone): rows are read two days around the range and bucketed by their stored date.
    /// <c>times</c> are UTC midnights of the dates (plus the shift's slot fraction), labels come from <see cref="Dates"/>/<see cref="Shifts"/>.
    /// </summary>
    public static BucketPlan Site(DateTimeOffset from, DateTimeOffset to, TimeZoneInfo reference, IReadOnlyList<string>? shiftNames)
    {
        ArgumentNullException.ThrowIfNull(reference);
        var first = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(from, reference).DateTime);
        var last = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(to.AddMilliseconds(-1), reference).DateTime);
        var perDay = shiftNames is { Count: > 0 } ? shiftNames.Count : 1;
        var days = last.DayNumber - first.DayNumber + 1;
        if ((long)days * perDay > SeriesRequest.MaxBuckets) throw TooMany();
        var starts = new long[days * perDay];
        var dates = new DateOnly[starts.Length];
        var names = shiftNames is null ? null : new string[starts.Length];
        for (var d = 0; d < days; d++)
        {
            var date = first.AddDays(d);
            var midnight = new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).ToUnixTimeMilliseconds();
            for (var i = 0; i < perDay; i++)
            {
                starts[d * perDay + i] = midnight + i * (DayMs / perDay);
                dates[d * perDay + i] = date;
                if (names is not null) names[d * perDay + i] = shiftNames![i];
            }
        }
        var end = new DateTimeOffset(last.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).ToUnixTimeMilliseconds();
        return new BucketPlan(shiftNames is null ? SeriesBuckets.ProductionDay : SeriesBuckets.Shift,
            shiftNames is null ? BucketKind.SiteDay : BucketKind.SiteShift, shiftNames is null ? DayMs : ShiftMs, starts, end, reference, first, 0,
            DayOfWeek.Monday)
        {
            Dates = dates, Shifts = names, ShiftNames = shiftNames is null ? null : [.. shiftNames],
            QueryFrom = from.AddDays(-2).ToUnixTimeMilliseconds(), QueryTo = to.AddDays(2).ToUnixTimeMilliseconds(),
        };
    }

    /// <summary>Writes <c>"timeZone"</c> (null per site), and when present <c>"zoneMode"</c>, <c>"dates"</c> and <c>"shifts"</c>.</summary>
    public void WriteZone(System.Text.Json.Utf8JsonWriter w)
    {
        ArgumentNullException.ThrowIfNull(w);
        if (PerSite) w.WriteNull("timeZone"); else w.WriteString("timeZone", ZoneId);
        if (ZoneMode is { } mode) w.WriteString("zoneMode", mode);
        if (Dates is { } dates)
        {
            w.WriteStartArray("dates");
            foreach (var d in dates) w.WriteStringValue(d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
            w.WriteEndArray();
        }
        if (Shifts is { } shifts)
        {
            w.WriteStartArray("shifts");
            foreach (var s in shifts) w.WriteStringValue(s);
            w.WriteEndArray();
        }
    }

    /// <summary>Every shift name of <paramref name="calendars"/>, ordered by start time then name (the per-site slot order).</summary>
    public static IReadOnlyList<string> ShiftOrder(IEnumerable<WorkCalendar> calendars)
    {
        ArgumentNullException.ThrowIfNull(calendars);
        return [.. calendars.SelectMany(c => c.Shifts).GroupBy(s => s.Name, StringComparer.Ordinal)
            .Select(g => (Name: g.Key, Start: g.Min(s => s.Start))).OrderBy(s => s.Start).ThenBy(s => s.Name, StringComparer.Ordinal).Select(s => s.Name)];
    }
}
