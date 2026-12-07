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
    /// <summary>IANA zone the buckets are aligned to (day / week / month buckets: local midnights; 2h–12h: local wall clock); null = the
    /// caller's viewer zone (REST and MCP), UTC where no caller is known.</summary>
    public string? TimeZone { get; init; }
    /// <summary>First day of week buckets (<c>weekStart</c>: <c>mon</c> / <c>sun</c> / <c>sat</c>); null = the caller's week start.</summary>
    public DayOfWeek? WeekStart { get; init; }

    /// <summary><c>zoneMode</c> (<see cref="SeriesZoneModes"/>): which zone the buckets follow when <see cref="TimeZone"/> is not pinned.
    /// The endpoint resolves it into <see cref="TimeZone"/>, <see cref="Clock"/> or <see cref="PerSite"/>; the response echoes it.</summary>
    public string? ZoneMode { get; init; }
    /// <summary>Production-day / shift buckets in one zone: the clock (zone and calendar) cutting them (server-side only).</summary>
    public Time.BusinessClock? Clock { get; init; }
    /// <summary>Production-day / shift buckets per site: from the rows' stored <c>production_date</c> / <c>shift</c> (server-side only);
    /// the shift names of the grid (every calendar's shifts, by start time).</summary>
    public IReadOnlyList<string>? PerSite { get; init; }

    /// <summary>This request with the caller's zone and week start where the request names none.</summary>
    public SeriesRequest WithDefaults(string timeZone, DayOfWeek weekStart) =>
        TimeZone is not null && WeekStart is not null ? this : With(TimeZone ?? timeZone, WeekStart ?? weekStart);

    /// <summary>A copy with another zone and week start (and optionally the resolved business-time fields).</summary>
    public SeriesRequest With(string? timeZone, DayOfWeek? weekStart, string? zoneMode = null, Time.BusinessClock? clock = null,
        IReadOnlyList<string>? perSite = null) => new()
    {
        From = From, To = To, Bucket = Bucket, Points = Points, Series = Series, SplitBy = SplitBy, Top = Top, Filter = Filter,
        TimeZone = timeZone, WeekStart = weekStart, ZoneMode = zoneMode ?? ZoneMode, Clock = clock ?? Clock, PerSite = perSite ?? PerSite,
    };
}

/// <summary>Values of <see cref="SeriesRequest.ZoneMode"/>.</summary>
public static class SeriesZoneModes
{
    /// <summary>The site's zone: one object's zone (object series), or per site (cross-site production-day and shift buckets).</summary>
    public const string Business = "business";
    public const string Viewer = "viewer", Tenant = "tenant", Utc = "utc";
}

/// <summary>An aggregate of a numeric member per bucket; the response names it <c>Avg(Temperature)</c>.</summary>
public sealed record SeriesSpec(string Field, TrendAggregate Function)
{
    public string Label => SeriesBuckets.FunctionLabel(Function) + "(" + Field + ")";
}

/// <summary>The allow-list of bucket widths and the automatic choice.</summary>
public static class SeriesBuckets
{
    /// <summary>Widths in seconds, shortest first (nominal for calendar buckets): <c>1d</c>, <c>1w</c> and <c>1mo</c> are calendar days,
    /// weeks (from the week start) and months in the request time zone; <c>2h</c>–<c>12h</c> are aligned to the local wall clock.</summary>
    public static readonly IReadOnlyList<(string Name, long Seconds)> Allowed =
    [
        ("1s", 1), ("5s", 5), ("10s", 10), ("15s", 15), ("30s", 30),
        ("1m", 60), ("5m", 300), ("10m", 600), ("15m", 900), ("30m", 1800),
        ("1h", 3600), ("2h", 7200), ("3h", 10800), ("6h", 21600), ("12h", 43200), ("1d", 86400),
        ("1w", 604_800), ("1mo", 2_629_746),
    ];

    public const string Day = "1d", Week = "1w", Month = "1mo";
    /// <summary>Business buckets (README "Business time zones and work calendars"): production days and shift occurrences.</summary>
    public const string ProductionDay = "productionDay", Shift = "shift";

    public static bool IsBusiness(string? bucket) => bucket is ProductionDay or Shift;

    /// <summary>The width of an allowed bucket name; null when not allowed.</summary>
    public static long? Seconds(string name)
    {
        foreach (var (n, s) in Allowed)
            if (n == name) return s;
        return null;
    }

    /// <summary>The smallest allowed width giving at most <paramref name="points"/> buckets over <paramref name="range"/> (else 1mo).</summary>
    public static string Auto(TimeSpan range, int points)
    {
        foreach (var (name, seconds) in Allowed)
            if (Math.Ceiling(range.TotalSeconds / seconds) <= points) return name;
        return Month;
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

