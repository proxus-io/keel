using Keel.Runtime.Time;

namespace Keel.Runtime.Telemetry;

/// <summary>How a bucket grid is cut (and how SQL computes a row's slot).</summary>
public enum BucketKind : byte
{
    /// <summary>Fixed UTC widths (up to 1h), aligned with the zone's offset at the start.</summary>
    Fixed,
    /// <summary>2h–12h aligned to the local wall clock: a bucket spanning a DST change is shorter or longer.</summary>
    LocalFixed,
    /// <summary>Local calendar days (23 / 25 hours across DST changes).</summary>
    Day,
    /// <summary>Local calendar weeks from the week start.</summary>
    Week,
    /// <summary>Local calendar months.</summary>
    Month,
    /// <summary>Production days or shift occurrences of one clock (instant ranges computed in C#; shifts may leave gaps).</summary>
    Grid,
    /// <summary>Per site: the rows' stored production dates.</summary>
    SiteDay,
    /// <summary>Per site: the rows' stored production dates and shift names.</summary>
    SiteShift,
}

/// <summary>
/// The bucket grid of a series request: <see cref="Count"/> buckets starting at <see cref="Starts"/> (UTC milliseconds), the last one
/// ending at <see cref="End"/>. Widths up to 1h are fixed and aligned to multiples of the width in local time (the zone's offset at the
/// start); 2h–12h buckets are aligned to the local wall clock across DST changes (a Berlin 6h bucket 00:00–06:00 on the spring-forward day
/// lasts 5 hours); <c>1d</c>, <c>1w</c> and <c>1mo</c> are local calendar days, weeks (from <see cref="WeekStart"/>) and months. The grid
/// covers the requested range completely: the first bucket may start before <c>from</c>, the last end after <c>to</c>, and the query reads
/// exactly the grid's range so the first and last buckets are complete.
/// </summary>
public sealed partial class BucketPlan
{
    private BucketPlan(string bucket, BucketKind kind, long widthMs, long[] starts, long end, TimeZoneInfo zone, DateOnly originDay,
        long originLocal, DayOfWeek weekStart)
    {
        Bucket = bucket;
        Kind = kind;
        WidthMs = widthMs;
        Starts = starts;
        End = end;
        Zone = zone;
        OriginDay = originDay;
        OriginLocal = originLocal;
        WeekStart = weekStart;
    }

    public string Bucket { get; }
    public BucketKind Kind { get; }
    /// <summary>Nominal width (a calendar day counts 86 400 000, a month 2 629 746 000).</summary>
    public long WidthMs { get; }
    /// <summary>Buckets of varying length (calendar and local wall-clock buckets): clients use <see cref="Starts"/>, not the width.</summary>
    public bool IsCalendar => Kind != BucketKind.Fixed;
    public long[] Starts { get; }
    public long End { get; }
    public int Count => Starts.Length;
    public TimeZoneInfo Zone { get; }
    /// <summary>IANA id of <see cref="Zone"/>.</summary>
    public string ZoneId => KeelTimeZones.IdOf(Zone);
    /// <summary>Calendar buckets: the local date of the first bucket (a week start or the first of a month for weeks / months).</summary>
    public DateOnly OriginDay { get; }
    /// <summary><see cref="BucketKind.LocalFixed"/>: the first bucket's local wall-clock start as milliseconds since 1970-01-01T00:00 (no zone).</summary>
    public long OriginLocal { get; }
    public DayOfWeek WeekStart { get; }
    /// <summary>The first bucket's start (UTC milliseconds): fixed widths compute their slot as <c>(time - Origin) / WidthMs</c>.</summary>
    public long Origin => Starts[0];
    /// <summary><see cref="BucketKind.Month"/>: months since year 0 of <see cref="OriginDay"/> (<c>year * 12 + month - 1</c>).</summary>
    public long OriginMonth => OriginDay.Year * 12L + OriginDay.Month - 1;
    /// <summary>Start of the time range read (the grid's first start; per-site grids read a wider range).</summary>
    public DateTimeOffset From => DateTimeOffset.FromUnixTimeMilliseconds(QueryFrom ?? Starts[0]);
    /// <summary>End of the time range read.</summary>
    public DateTimeOffset To => DateTimeOffset.FromUnixTimeMilliseconds(QueryTo ?? End);

    /// <summary>The grid for [<paramref name="from"/>, <paramref name="to"/>); throws <see cref="KeelQueryException"/> above <see cref="SeriesRequest.MaxBuckets"/>.</summary>
    public static BucketPlan Create(DateTimeOffset from, DateTimeOffset to, string bucket, TimeZoneInfo zone, DayOfWeek weekStart = DayOfWeek.Monday)
    {
        var seconds = SeriesBuckets.Seconds(bucket) ?? throw new KeelQueryException($"Unknown bucket '{bucket}'.");
        var toMs = to.ToUnixTimeMilliseconds();
        var firstDay = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(from, zone).DateTime);
        switch (bucket)
        {
            case SeriesBuckets.Day:
                return Calendar(bucket, BucketKind.Day, seconds, firstDay, d => d.AddDays(1), toMs, zone, weekStart);
            case SeriesBuckets.Week:
            {
                var origin = firstDay.AddDays(-(((int)firstDay.DayOfWeek - (int)weekStart + 7) % 7));
                return Calendar(bucket, BucketKind.Week, seconds, origin, d => d.AddDays(7), toMs, zone, weekStart);
            }
            case SeriesBuckets.Month:
                return Calendar(bucket, BucketKind.Month, seconds, new DateOnly(firstDay.Year, firstDay.Month, 1), d => d.AddMonths(1), toMs, zone, weekStart);
        }
        var width = seconds * 1000;
        if (seconds >= 7200 && zone != TimeZoneInfo.Utc) return LocalFixed(bucket, width, from, toMs, zone, weekStart);
        var offset = (long)zone.GetUtcOffset(from).TotalMilliseconds;
        var originMs = Math.DivRem(from.ToUnixTimeMilliseconds() + offset, width, out var rem) * width - offset;
        if (rem < 0) originMs -= width;
        var count = (toMs - originMs + width - 1) / width;
        if (count > SeriesRequest.MaxBuckets) throw TooMany();
        var grid = new long[count];
        for (var i = 0; i < count; i++) grid[i] = originMs + i * width;
        return new BucketPlan(bucket, BucketKind.Fixed, width, grid, originMs + count * width, zone, default, 0, weekStart);
    }

    private static BucketPlan Calendar(string bucket, BucketKind kind, long seconds, DateOnly origin, Func<DateOnly, DateOnly> next, long toMs,
        TimeZoneInfo zone, DayOfWeek weekStart)
    {
        var starts = new List<long>();
        var day = origin;
        var start = LocalMidnight(day, zone);
        while (start < toMs)
        {
            if (starts.Count == SeriesRequest.MaxBuckets) throw TooMany();
            starts.Add(start);
            day = next(day);
            start = LocalMidnight(day, zone);
        }
        return new BucketPlan(bucket, kind, seconds * 1000, [.. starts], start, zone, origin, 0, weekStart);
    }

    private static BucketPlan LocalFixed(string bucket, long width, DateTimeOffset from, long toMs, TimeZoneInfo zone, DayOfWeek weekStart)
    {
        var wall = WallMs(TimeZoneInfo.ConvertTime(from, zone).DateTime);
        var origin = Math.DivRem(wall, width, out var rem) * width;
        if (rem < 0) origin -= width;
        var starts = new List<long>();
        var k = 0L;
        var start = Instant(origin, zone);
        while (start < toMs)
        {
            if (starts.Count == SeriesRequest.MaxBuckets) throw TooMany();
            starts.Add(start);
            start = Instant(origin + ++k * width, zone);
        }
        return new BucketPlan(bucket, BucketKind.LocalFixed, width, [.. starts], start, zone, default, origin, weekStart);
    }

    private static long WallMs(DateTime local) => (local.Ticks - DateTime.UnixEpoch.Ticks) / TimeSpan.TicksPerMillisecond;

    private static long Instant(long wallMs, TimeZoneInfo zone) =>
        KeelTimeZones.FromLocal(new DateTime(DateTime.UnixEpoch.Ticks + wallMs * TimeSpan.TicksPerMillisecond, DateTimeKind.Unspecified), zone)
            .ToUnixTimeMilliseconds();

    /// <summary>UTC milliseconds of the start of <paramref name="day"/> in <paramref name="zone"/> (a skipped midnight moves to the first valid quarter hour).</summary>
    public static long LocalMidnight(DateOnly day, TimeZoneInfo zone) => KeelTimeZones.StartOfDay(day, zone).ToUnixTimeMilliseconds();

    /// <summary>The bucket index of <paramref name="instant"/> (UTC ms) on this grid, or -1 outside it (the in-memory twin of the SQL slot).</summary>
    public int SlotOf(long instant)
    {
        if (Kind is BucketKind.SiteDay or BucketKind.SiteShift) return -1; // slots come from stored columns, not instants
        if (Ends is { } ends)
        {
            var g = Array.BinarySearch(Starts, instant);
            g = g >= 0 ? g : ~g - 1;
            return g >= 0 && instant < ends[g] ? g : -1;
        }
        if (instant < Starts[0] || instant >= End) return -1;
        var i = Array.BinarySearch(Starts, instant);
        return i >= 0 ? i : ~i - 1;
    }

    private static KeelQueryException TooMany() =>
        new($"The range needs more than {SeriesRequest.MaxBuckets} buckets: choose a wider bucket or 'auto'.");
}
