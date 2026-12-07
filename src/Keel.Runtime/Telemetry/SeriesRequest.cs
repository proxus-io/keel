using Keel.Criteria;

namespace Keel.Runtime.Telemetry;

/// <summary>
/// A time-bucketed aggregation of a telemetry entity (<c>POST /api/telemetry/{entity}/series</c>): one value per bucket for every
/// <see cref="Series"/> spec, optionally split by <see cref="SplitBy"/> into the <see cref="Top"/> keys with the most rows (the rest are
/// summed up as "others"). Every field is validated against the caller's readable members, like a grouped query.
/// </summary>
public sealed class SeriesRequest
{
    public const int DefaultPoints = 300, MinPoints = 2, MaxBuckets = 5000;
    public const int DefaultTop = 8, MaxTop = 20, MaxSeries = 12;
    /// <summary>Upper bound of the values of one response: buckets × specs × (keys + others).</summary>
    public const int MaxValues = 250_000;

    /// <summary>Inclusive lower bound on the time member (required).</summary>
    public DateTimeOffset? From { get; init; }
    /// <summary>Exclusive upper bound on the time member (required).</summary>
    public DateTimeOffset? To { get; init; }
    /// <summary>Bucket width from <see cref="SeriesBuckets.Allowed"/> (<c>1m</c>, <c>1h</c>, <c>1d</c>, ...); null or <c>auto</c> picks one.</summary>
    public string? Bucket { get; init; }
    /// <summary>Target number of buckets for <c>auto</c> (2..5000): the smallest allowed width with at most this many buckets.</summary>
    public int Points { get; init; } = DefaultPoints;
    public IReadOnlyList<SeriesSpec> Series { get; init; } = [];
    /// <summary>Member splitting the result into one series per value (root member: string, enum, Guid, int, long or bool).</summary>
    public string? SplitBy { get; init; }
    /// <summary>Number of split keys returned (1..20, by row count); the remaining keys form one "others" series.</summary>
    public int Top { get; init; } = DefaultTop;
    public CriteriaNode? Filter { get; init; }
    /// <summary>IANA zone the buckets are aligned to (day buckets: local midnights); null = UTC.</summary>
    public string? TimeZone { get; init; }
}

/// <summary>An aggregate of a numeric member per bucket; the response names it <c>Avg(Temperature)</c>.</summary>
public sealed record SeriesSpec(string Field, TrendAggregate Function)
{
    public string Label => SeriesBuckets.FunctionLabel(Function) + "(" + Field + ")";
}

/// <summary>The allow-list of bucket widths and the automatic choice.</summary>
public static class SeriesBuckets
{
    /// <summary>Widths in seconds, shortest first; <c>1d</c> is a calendar day in the request time zone.</summary>
    public static readonly IReadOnlyList<(string Name, long Seconds)> Allowed =
    [
        ("1s", 1), ("5s", 5), ("10s", 10), ("15s", 15), ("30s", 30),
        ("1m", 60), ("5m", 300), ("10m", 600), ("15m", 900), ("30m", 1800),
        ("1h", 3600), ("2h", 7200), ("3h", 10800), ("6h", 21600), ("12h", 43200), ("1d", 86400),
    ];

    public const string Day = "1d";

    /// <summary>The width of an allowed bucket name; null when not allowed.</summary>
    public static long? Seconds(string name)
    {
        foreach (var (n, s) in Allowed)
            if (n == name) return s;
        return null;
    }

    /// <summary>The smallest allowed width giving at most <paramref name="points"/> buckets over <paramref name="range"/> (else 1d).</summary>
    public static string Auto(TimeSpan range, int points)
    {
        foreach (var (name, seconds) in Allowed)
            if (Math.Ceiling(range.TotalSeconds / seconds) <= points) return name;
        return Day;
    }

    public static string FunctionLabel(TrendAggregate fn) => fn switch
    {
        TrendAggregate.Avg => "Avg",
        TrendAggregate.Min => "Min",
        TrendAggregate.Max => "Max",
        TrendAggregate.Sum => "Sum",
        TrendAggregate.Count => "Count",
        TrendAggregate.Last => "Last",
        _ => throw new ArgumentOutOfRangeException(nameof(fn)),
    };

    public static string FunctionName(TrendAggregate fn) => FunctionLabel(fn).ToLowerInvariant();
}

/// <summary>
/// The bucket grid of a series request: <see cref="Count"/> buckets starting at <see cref="Starts"/> (UTC milliseconds), the last one
/// ending at <see cref="End"/>. Fixed widths are aligned to multiples of the width in local time (the zone's offset at the start), so
/// hours, 6 h and 12 h buckets start at local wall-clock boundaries; <c>1d</c> buckets are the local calendar days (23 or 25 hours
/// across DST changes). The grid covers the requested range completely: the first bucket may start before <c>from</c>, the last end after
/// <c>to</c>, and the query reads exactly the grid's range so the first and last buckets are complete.
/// </summary>
public sealed class BucketPlan
{
    private BucketPlan(string bucket, long widthMs, bool calendar, long[] starts, long end, TimeZoneInfo zone, DateOnly originDay)
    {
        Bucket = bucket;
        WidthMs = widthMs;
        IsCalendar = calendar;
        Starts = starts;
        End = end;
        Zone = zone;
        OriginDay = originDay;
    }

    public string Bucket { get; }
    /// <summary>Nominal width (a calendar day counts 86 400 000).</summary>
    public long WidthMs { get; }
    /// <summary>Day buckets: slots are local calendar days counted from <see cref="OriginDay"/>.</summary>
    public bool IsCalendar { get; }
    public long[] Starts { get; }
    public long End { get; }
    public int Count => Starts.Length;
    public TimeZoneInfo Zone { get; }
    /// <summary>The local date of the first day bucket.</summary>
    public DateOnly OriginDay { get; }
    /// <summary>The first bucket's start (UTC milliseconds): fixed widths compute their slot as <c>(time - Origin) / WidthMs</c>.</summary>
    public long Origin => Starts[0];
    public DateTimeOffset From => DateTimeOffset.FromUnixTimeMilliseconds(Starts[0]);
    public DateTimeOffset To => DateTimeOffset.FromUnixTimeMilliseconds(End);

    /// <summary>The grid for [<paramref name="from"/>, <paramref name="to"/>); throws <see cref="KeelQueryException"/> above <see cref="SeriesRequest.MaxBuckets"/>.</summary>
    public static BucketPlan Create(DateTimeOffset from, DateTimeOffset to, string bucket, TimeZoneInfo zone)
    {
        var seconds = SeriesBuckets.Seconds(bucket) ?? throw new KeelQueryException($"Unknown bucket '{bucket}'.");
        var fromMs = from.ToUnixTimeMilliseconds();
        var toMs = to.ToUnixTimeMilliseconds();
        if (bucket == SeriesBuckets.Day)
        {
            var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(from, zone).DateTime);
            var starts = new List<long>();
            var start = LocalMidnight(day, zone);
            while (start < toMs)
            {
                if (starts.Count == SeriesRequest.MaxBuckets) throw TooMany();
                starts.Add(start);
                start = LocalMidnight(day.AddDays(starts.Count), zone);
            }
            return new BucketPlan(bucket, seconds * 1000, true, [.. starts], start, zone, day);
        }
        var width = seconds * 1000;
        var offset = (long)zone.GetUtcOffset(from).TotalMilliseconds;
        var origin = Math.DivRem(fromMs + offset, width, out var rem) * width - offset;
        if (rem < 0) origin -= width;
        var count = (toMs - origin + width - 1) / width;
        if (count > SeriesRequest.MaxBuckets) throw TooMany();
        var grid = new long[count];
        for (var i = 0; i < count; i++) grid[i] = origin + i * width;
        return new BucketPlan(bucket, width, false, grid, origin + count * width, zone, default);
    }

    /// <summary>UTC milliseconds of the start of <paramref name="day"/> in <paramref name="zone"/> (a skipped midnight moves to the first valid minute).</summary>
    public static long LocalMidnight(DateOnly day, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        var guard = 0;
        while (zone.IsInvalidTime(local) && guard++ < 24 * 4) local = local.AddMinutes(15);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone), TimeSpan.Zero).ToUnixTimeMilliseconds();
    }

    private static KeelQueryException TooMany() =>
        new($"The range needs more than {SeriesRequest.MaxBuckets} buckets: choose a wider bucket or 'auto'.");
}
