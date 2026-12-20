using System.Text.Json;
using Keel.Data.ClickHouse;
using Keel.Runtime.Telemetry;
using Keel.Security;

namespace Keel.Data.Tests.ClickHouse;

/// <summary>Trend series against ClickHouse 26.8: bucket values, gaps, local-day buckets, top-N split with others, last, security.</summary>
public sealed class SeriesTests(ClickHouseFixture ch)
{
    private static readonly EntityDescriptor S = Signal.Descriptor;
    private static readonly DateTimeOffset T0 = ClickHouseTests.RecentDay; // UTC midnight, recent enough for Signal's 30-day TTL
    private static readonly Guid A = Guid.Parse("a0000000-0000-4000-8000-000000000001"), B = Guid.Parse("b0000000-0000-4000-8000-000000000002");

    private static Signal Row(Guid source, DateTimeOffset at, double value, string kind = "temp") => new()
    {
        Source = source, Kind = kind, Value = value, At = at, Day = new DateOnly(2026, 1, 1), Shade = Shade.Green, Token = Guid.Empty,
    };

    private static SeriesRequest Request(DateTimeOffset from, DateTimeOffset to, string bucket, string? split = null, string? zone = null, int top = 8,
        params SeriesSpec[] series) => new()
    {
        From = from, To = to, Bucket = bucket, SplitBy = split, TimeZone = zone, Top = top,
        Series = series.Length == 0 ? [new SeriesSpec("Value", TrendAggregate.Avg)] : series,
    };

    private async Task<JsonElement> SeriesAsync(CriteriaContext ctx, SeriesRequest request, EntityPermissions? permissions = null, ClickHouseExecutor? executor = null)
    {
        using var doc = await Json(w => (executor ?? ch.Executor).WriteSeriesAsync(S, request, permissions ?? Admin(S), ctx, w, TimeSpan.FromSeconds(30)));
        return doc.RootElement.Clone();
    }

    private static string Values(JsonElement series, string label) => series.GetProperty("values").GetProperty(label).GetRawText();

    [Fact]
    public async Task HourBuckets_AggregatePerBucket_AndEmptyBucketsAreGaps()
    {
        var ctx = NewContext();
        await ClickHouseTests.InsertAsync(ch.Client, ctx,
        [
            Row(A, T0.AddMinutes(5), 10), Row(A, T0.AddMinutes(50), 20), // 00:00 bucket: avg 15, min 10, max 20, last 20
            Row(A, T0.AddHours(3).AddMinutes(1), 7),                    // 03:00 bucket; 01:00 and 02:00 are gaps
            Row(A, T0.AddHours(-1), 99), Row(A, T0.AddHours(4), 99),    // outside the range
        ]);
        var result = await SeriesAsync(ctx, Request(T0, T0.AddHours(4), "1h", series:
            [new("Value", TrendAggregate.Avg), new("Value", TrendAggregate.Min), new("Value", TrendAggregate.Max), new("Value", TrendAggregate.Last),
             new("Value", TrendAggregate.Count)]));
        Assert.Equal(4, result.GetProperty("times").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("splitBy").ValueKind);
        var s = Assert.Single(result.GetProperty("series").EnumerateArray());
        Assert.False(s.TryGetProperty("key", out _));
        Assert.Equal("[2,0,0,1]", s.GetProperty("count").GetRawText());
        Assert.Equal("[15,null,null,7]", Values(s, "Avg(Value)"));
        Assert.Equal("[10,null,null,7]", Values(s, "Min(Value)"));
        Assert.Equal("[20,null,null,7]", Values(s, "Max(Value)"));
        Assert.Equal("[20,null,null,7]", Values(s, "Last(Value)"));
        Assert.Equal("[2,null,null,1]", Values(s, "Count(Value)"));

        // Another tenant sees nothing: one series of gaps.
        var other = await SeriesAsync(NewContext(), Request(T0, T0.AddHours(4), "1h"));
        Assert.Equal("[null,null,null,null]", Values(Assert.Single(other.GetProperty("series").EnumerateArray()), "Avg(Value)"));
    }

    [Fact]
    public async Task FirstAndLastBuckets_AreComplete_TheQueryReadsTheWholeGrid()
    {
        var ctx = NewContext();
        await ClickHouseTests.InsertAsync(ch.Client, ctx, [Row(A, T0.AddMinutes(2), 1), Row(A, T0.AddMinutes(20), 3), Row(A, T0.AddMinutes(70), 5)]);
        // from 00:10 with 1h buckets: the first bucket starts at 00:00 and includes the 00:02 reading.
        var result = await SeriesAsync(ctx, Request(T0.AddMinutes(10), T0.AddMinutes(65), "1h"));
        Assert.Equal(T0.ToUnixTimeMilliseconds(), result.GetProperty("times")[0].GetInt64());
        Assert.Equal(T0.AddHours(2).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture), result.GetProperty("to").GetString());
        Assert.Equal("[2,1]", Assert.Single(result.GetProperty("series").EnumerateArray()).GetProperty("count").GetRawText());
    }

    [Fact]
    public async Task DayBuckets_FollowTheLocalCalendarDay()
    {
        var ctx = NewContext();
        // Istanbul is UTC+3: 20:59Z is still T0's day locally, 21:01Z is already the next day.
        await ClickHouseTests.InsertAsync(ch.Client, ctx,
            [Row(A, T0.AddHours(20).AddMinutes(59), 1), Row(A, T0.AddHours(21).AddMinutes(1), 2), Row(A, T0.AddHours(30), 4)]);
        var istanbul = await SeriesAsync(ctx, Request(T0.AddHours(-3), T0.AddHours(45), "1d", zone: "Europe/Istanbul"));
        Assert.True(istanbul.GetProperty("calendar").GetBoolean());
        Assert.Equal("Europe/Istanbul", istanbul.GetProperty("timeZone").GetString());
        Assert.Equal(T0.AddHours(-3).ToUnixTimeMilliseconds(), istanbul.GetProperty("times")[0].GetInt64());
        var local = Assert.Single(istanbul.GetProperty("series").EnumerateArray());
        Assert.Equal("[1,2]", local.GetProperty("count").GetRawText());
        Assert.Equal("[1,3]", Values(local, "Avg(Value)"));

        var utc = Assert.Single((await SeriesAsync(ctx, Request(T0, T0.AddHours(48), "1d"))).GetProperty("series").EnumerateArray());
        Assert.Equal("[2,1]", utc.GetProperty("count").GetRawText());
        Assert.Equal("[1.5,4]", Values(utc, "Avg(Value)"));
    }

    [Fact]
    public async Task Split_ReturnsTheTopKeys_ThenOthers()
    {
        var ctx = NewContext();
        var rows = new List<Signal>();
        void Add(string kind, int n, double value) { for (var i = 0; i < n; i++) rows.Add(Row(A, T0.AddMinutes(i), value, kind)); }
        Add("temp", 5, 20); Add("hum", 4, 40); Add("co2", 2, 400); Add("noise", 1, 60);
        await ClickHouseTests.InsertAsync(ch.Client, ctx, rows);

        var top2 = await SeriesAsync(ctx, Request(T0, T0.AddHours(1), "1h", "Kind", top: 2));
        Assert.True(top2.GetProperty("truncated").GetBoolean());
        Assert.Equal("Kind", top2.GetProperty("splitBy").GetString());
        var series = top2.GetProperty("series").EnumerateArray().ToList();
        Assert.Equal(["temp", "hum", null], series.Select(s => s.GetProperty("key").ValueKind == JsonValueKind.Null ? null : s.GetProperty("key").GetString()));
        Assert.True(series[2].GetProperty("other").GetBoolean());
        Assert.Equal("[3]", series[2].GetProperty("count").GetRawText());
        Assert.Equal("[286.6666666666667]", Values(series[2], "Avg(Value)"));

        var all = await SeriesAsync(ctx, Request(T0, T0.AddHours(1), "1h", "Kind", top: 4));
        Assert.False(all.GetProperty("truncated").GetBoolean());
        Assert.Equal(4, all.GetProperty("series").GetArrayLength());
        Assert.DoesNotContain(all.GetProperty("series").EnumerateArray(), s => s.GetProperty("other").GetBoolean());

        // No rows at all: no split series.
        Assert.Equal(0, (await SeriesAsync(NewContext(), Request(T0, T0.AddHours(1), "1h", "Kind"))).GetProperty("series").GetArrayLength());
    }

    [Fact]
    public async Task ObjectReadRules_RestrictKeysAndValues_ThroughTheRestrictedHostUser()
    {
        var engine = new SecurityEngine(Registry,
        [
            RoleDefinition.Create("NoB", PermissionPolicy.DenyAllByDefault).Allow(S.Id, Operations.Read)
                .DenyObjects(S.Id, Crit.Eq("Source", Operand.Of(B)), Operations.Read).Build(),
        ]);
        var ctx = NewContext();
        await ClickHouseTests.InsertAsync(ch.Client, ctx,
            [Row(A, T0.AddMinutes(1), 1), Row(B, T0.AddMinutes(2), 100), Row(B, T0.AddMinutes(3), 100), Row(B, T0.AddMinutes(4), 100)]);
        var result = await SeriesAsync(ctx, Request(T0, T0.AddHours(1), "1h", "Source", top: 1), engine.For(["NoB"]).For(S), ch.HostExecutor);
        // B has more rows but is unreadable: it can neither be a key nor push A into "others", and its values are nowhere.
        var s = Assert.Single(result.GetProperty("series").EnumerateArray());
        Assert.Equal(A, s.GetProperty("key").GetGuid());
        Assert.False(result.GetProperty("truncated").GetBoolean());
        Assert.Equal("[1]", Values(s, "Avg(Value)"));
    }
}
