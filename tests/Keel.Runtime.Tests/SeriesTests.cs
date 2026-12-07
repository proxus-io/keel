using System.Buffers;
using System.Text.Json;
using Keel.Runtime.Json;
using Keel.Runtime.Telemetry;
using Keel.Security;
using static Keel.Runtime.Tests.SqlAssert;

namespace Keel.Runtime.Tests;

/// <summary>Trend series: bucket choice and grid (time zones, DST), the compiled ClickHouse SQL with security predicates, caps, JSON.</summary>
public sealed class SeriesTests
{
    private static readonly EntityDescriptor R = SensorReading.Descriptor;
    private static readonly EntityPermissions Operator = As(R, SampleRoles.TelemetryOperator);
    private const string Dt = "DateTime64(3, 'UTC')";
    private static readonly Guid Hidden = Guid.Parse("0bad0000-0000-4000-8000-000000000001");

    /// <summary>SensorReading readable except the device <see cref="Hidden"/> (object deny) and the Quality member (member deny).</summary>
    private static readonly SecurityEngine Restricted = new(Registry,
    [
        RoleDefinition.Create("Restricted", PermissionPolicy.DenyAllByDefault)
            .Allow(R.Id, Operations.Read)
            .DenyObjects(R.Id, Crit.Eq("DeviceId", Operand.Of(Hidden)), Operations.Read)
            .DenyMembers(R.Id, Operations.Read, "Quality")
            .Build(),
    ]);

    private static EntityPermissions RestrictedReader => Restricted.For(["Restricted"]).For(R);

    private static readonly DateTimeOffset Day = new(2026, 12, 4, 0, 0, 0, TimeSpan.Zero);

    private static SeriesRequest Request(TimeSpan range, string? bucket = "1h", string? split = null, string? zone = null, params SeriesSpec[] series) => new()
    {
        From = Day, To = Day + range, Bucket = bucket, SplitBy = split, TimeZone = zone,
        Series = series.Length == 0 ? [new SeriesSpec("Value", TrendAggregate.Avg)] : series,
    };

    // ----------------------------------------------------------------- buckets

    [Theory]
    [InlineData(1, 300, "15s")]
    [InlineData(24, 300, "5m")]
    [InlineData(24 * 7, 300, "1h")]
    [InlineData(24 * 30, 300, "3h")]
    [InlineData(24 * 30, 50, "1d")]
    [InlineData(24 * 366, 300, "1w")]
    [InlineData(24 * 366 * 3, 100, "1mo")]
    [InlineData(24, 2, "12h")]
    public void Auto_PicksTheSmallestBucketWithinTheTarget(int hours, int points, string expected) =>
        Assert.Equal(expected, SeriesBuckets.Auto(TimeSpan.FromHours(hours), points));

    [Fact]
    public void FixedBuckets_AreAlignedToLocalWallClock()
    {
        // 10:37Z is 13:37 in Istanbul (+03): 6-hour buckets start at local 12:00 = 09:00Z and cover the whole range.
        var from = new DateTimeOffset(2026, 12, 4, 10, 37, 0, TimeSpan.Zero);
        var plan = BucketPlan.Create(from, from.AddHours(24), "6h", TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul"));
        Assert.Equal(new DateTimeOffset(2026, 12, 4, 9, 0, 0, TimeSpan.Zero), plan.From);
        Assert.Equal(5, plan.Count);
        Assert.Equal(new DateTimeOffset(2026, 12, 5, 15, 0, 0, TimeSpan.Zero), plan.To);
        Assert.All(plan.Starts.Zip(plan.Starts.Skip(1)), p => Assert.Equal(6 * 3_600_000L, p.Second - p.First));

        var utc = BucketPlan.Create(from, from.AddHours(1), "15m", TimeZoneInfo.Utc);
        Assert.Equal(new DateTimeOffset(2026, 12, 4, 10, 30, 0, TimeSpan.Zero), utc.From);
        Assert.Equal(5, utc.Count); // 10:30 .. 11:45
    }

    [Fact]
    public void DayBuckets_AreLocalCalendarDays_AcrossDst()
    {
        // Berlin switches to summer time on 2026-03-29: that day has 23 hours.
        var berlin = TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin");
        var plan = BucketPlan.Create(new DateTimeOffset(2026, 3, 28, 12, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 3, 31, 0, 0, 0, TimeSpan.Zero), "1d", berlin);
        Assert.True(plan.IsCalendar);
        Assert.Equal(new DateOnly(2026, 3, 28), plan.OriginDay);
        Assert.Equal(
            [new DateTimeOffset(2026, 3, 27, 23, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 3, 28, 23, 0, 0, TimeSpan.Zero),
             new DateTimeOffset(2026, 3, 29, 22, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 3, 30, 22, 0, 0, TimeSpan.Zero)],
            plan.Starts.Select(DateTimeOffset.FromUnixTimeMilliseconds));
        Assert.Equal(new DateTimeOffset(2026, 3, 31, 22, 0, 0, TimeSpan.Zero), plan.To);
        Assert.Equal(23 * 3_600_000L, plan.Starts[2] - plan.Starts[1]);
    }

    [Fact]
    public void TooManyBuckets_Is400()
    {
        var ex = Assert.Throws<KeelQueryException>(() => ClickHouse.PlanSeries(R, Request(TimeSpan.FromHours(2), "1s"), Operator));
        Assert.Contains("more than 5000 buckets", ex.Message);
        Assert.Equal(5000, ClickHouse.PlanSeries(R, Request(TimeSpan.FromSeconds(5000), "1s"), Operator).Buckets.Count);
    }

    [Fact]
    public void Limits_AreEnforced()
    {
        Assert.Contains("'from' and 'to'", Assert.Throws<KeelQueryException>(() =>
            ClickHouse.PlanSeries(R, new SeriesRequest { To = Day, Series = [new SeriesSpec("Value", TrendAggregate.Avg)] }, Operator)).Message);
        Assert.Contains("later than", Assert.Throws<KeelQueryException>(() => ClickHouse.PlanSeries(R, Request(TimeSpan.Zero), Operator)).Message);
        Assert.Contains("maximum of 366 days", Assert.Throws<KeelQueryException>(() =>
            ClickHouse.PlanSeries(R, Request(TimeSpan.FromDays(367), "1d"), Operator)).Message);
        Assert.Contains("Unknown bucket", Assert.Throws<KeelQueryException>(() => ClickHouse.PlanSeries(R, Request(TimeSpan.FromDays(1), "7m"), Operator)).Message);
        Assert.Contains("time zone", Assert.Throws<KeelQueryException>(() =>
            ClickHouse.PlanSeries(R, Request(TimeSpan.FromDays(1), zone: "Mars/Olympus"), Operator)).Message);
        Assert.Contains("at least one", Assert.Throws<KeelQueryException>(() =>
            ClickHouse.PlanSeries(R, Request(TimeSpan.FromDays(1)) is var r ? new SeriesRequest { From = r.From, To = r.To } : null!, Operator)).Message);
        // Values cap: 5000 buckets × 12 series × (20 keys + others) would be 1 260 000 values.
        var specs = Enumerable.Range(0, 6).SelectMany(_ => new[] { new SeriesSpec("Value", TrendAggregate.Avg) })
            .Concat([new("Value", TrendAggregate.Min), new("Value", TrendAggregate.Max), new("Value", TrendAggregate.Sum), new("Value", TrendAggregate.Last),
                new("Quality", TrendAggregate.Avg), new("Quality", TrendAggregate.Max)]).ToArray();
        var wide = new SeriesRequest { From = Day, To = Day.AddSeconds(5000), Bucket = "1s", Series = specs, SplitBy = "Metric", Top = 20 };
        Assert.Contains("250000 values", Assert.Throws<KeelQueryException>(() => ClickHouse.PlanSeries(R, wide, Operator)).Message);
    }

    // ----------------------------------------------------------------- SQL

    [Fact]
    public void Series_WithoutSplit_IsOneGroupedStatement()
    {
        var plan = ClickHouse.PlanSeries(R, Request(TimeSpan.FromHours(3), "1h", null, null,
            new SeriesSpec("Value", TrendAggregate.Avg), new SeriesSpec("Value", TrendAggregate.Min), new SeriesSpec("Value", TrendAggregate.Last),
            new SeriesSpec("Value", TrendAggregate.Avg)), Operator);
        var spec = ClickHouse.BuildSeries(plan, Context);
        Golden(spec,
            "SELECT intDiv(toUnixTimestamp64Milli(t.`timestamp`) - {p4:Int64}, {p5:Int64}) AS __keel_slot, count(*), avg(t.`value`), min(t.`value`), "
            + "argMax(t.`value`, t.`timestamp`) FROM `telemetry`.`sensor_reading` AS t WHERE t.`tenant_id` = {p1:UUID} AND t.`timestamp` >= {p2:" + Dt
            + "} AND t.`timestamp` < {p3:" + Dt + "} GROUP BY __keel_slot ORDER BY __keel_slot LIMIT 4",
            $"p1:Guid={T}", "p2:DateTime=2026-12-04T00:00:00.0000000+00:00", "p3:DateTime=2026-12-04T03:00:00.0000000+00:00",
            $"p4:Int64={Day.ToUnixTimeMilliseconds()}", "p5:Int64=3600000");
        Assert.Equal("$slot:Int64, count:Int64, Avg(Value):Double, Min(Value):Double, Last(Value):Double", Columns(spec));
    }

    [Fact]
    public void Series_WithSplit_UsesTheTopKeys_AndAnOthersGroup_InLocalDays()
    {
        var plan = ClickHouse.PlanSeries(R, Request(TimeSpan.FromDays(2), "1d", "Metric", "Europe/Istanbul") is var r
            ? new SeriesRequest { From = r.From, To = r.To, Bucket = r.Bucket, SplitBy = r.SplitBy, TimeZone = r.TimeZone, Series = r.Series, Top = 2,
                Filter = Crit.Ge("Quality", Operand.Of(100)) }
            : null!, Operator);
        var keys = ClickHouse.BuildSeriesKeys(plan, Context);
        // 00:00Z is 03:00 in Istanbul: the grid is 3 local days (21:00Z the day before .. 21:00Z) and the query reads the whole grid.
        Golden(keys,
            "SELECT t.`metric`, count(*) FROM `telemetry`.`sensor_reading` AS t WHERE t.`tenant_id` = {p1:UUID} AND t.`timestamp` >= {p2:" + Dt
            + "} AND t.`timestamp` < {p3:" + Dt + "} AND t.`quality` >= {p4:Int32} GROUP BY t.`metric` ORDER BY count(*) DESC, t.`metric` ASC LIMIT 3",
            $"p1:Guid={T}", "p2:DateTime=2026-12-03T21:00:00.0000000+00:00", "p3:DateTime=2026-12-06T21:00:00.0000000+00:00", "p4:Int32=100");

        var series = ClickHouse.BuildSeries(plan, Context, [TypedValue.String("temp"), TypedValue.String("hum")]);
        Assert.Equal(
            "SELECT dateDiff('day', {p5:Date32}, toDate32(t.`timestamp`, {p6:String})) AS __keel_slot, NOT (t.`metric` IN ({p7:String}, {p8:String})) AS __keel_other, "
            + "if(__keel_other, NULL, t.`metric`) AS __keel_key, count(*), avg(t.`value`) FROM `telemetry`.`sensor_reading` AS t WHERE t.`tenant_id` = {p1:UUID} "
            + "AND t.`timestamp` >= {p2:" + Dt + "} AND t.`timestamp` < {p3:" + Dt + "} AND t.`quality` >= {p4:Int32} "
            + "GROUP BY __keel_slot, __keel_other, __keel_key ORDER BY __keel_slot LIMIT 10", series.Sql);
        Assert.Equal(new DateOnly(2026, 12, 4), series.Parameters[4].Value.AsDate);
        Assert.Equal("Europe/Istanbul", series.Parameters[5].Value.AsString);
        Assert.Equal("$slot:Int64, $other:Boolean, $key:String, count:Int64, Avg(Value):Double", Columns(series));
    }

    [Fact]
    public void Security_ReadPredicateRestrictsBothStatements_AndHiddenMembersAreUnknown()
    {
        var p = RestrictedReader;
        var plan = ClickHouse.PlanSeries(R, Request(TimeSpan.FromHours(3), split: "DeviceId"), p);
        var keys = ClickHouse.BuildSeriesKeys(plan, Context);
        var series = ClickHouse.BuildSeries(plan, Context, [TypedValue.Guid(Guid.NewGuid())]);
        foreach (var spec in new[] { keys, series })
        {
            // The object deny is part of WHERE (over true data, before grouping and before the top keys are chosen).
            Assert.Contains("t.`device_id` = {p2:UUID}", spec.Sql);
            Assert.Equal(Hidden, spec.Parameters[1].Value.AsGuid);
            Assert.True(spec.Sql.IndexOf("t.`device_id` = {p2:UUID}", StringComparison.Ordinal) < spec.Sql.IndexOf("GROUP BY", StringComparison.Ordinal));
        }

        // A denied member fails exactly like an unknown one: as a series, as a split, and inside the filter.
        var hidden = Assert.Throws<KeelQueryException>(() =>
            ClickHouse.PlanSeries(R, Request(TimeSpan.FromHours(1), series: new SeriesSpec("Quality", TrendAggregate.Avg)), p)).Message;
        var unknown = Assert.Throws<KeelQueryException>(() =>
            ClickHouse.PlanSeries(R, Request(TimeSpan.FromHours(1), series: new SeriesSpec("Nope", TrendAggregate.Avg)), p)).Message;
        Assert.Equal(unknown.Replace("Nope", "Quality", StringComparison.Ordinal), hidden);
        Assert.Throws<KeelQueryException>(() => ClickHouse.PlanSeries(R, Request(TimeSpan.FromHours(1), split: "Quality"), p));
        var filtered = ClickHouse.PlanSeries(R, new SeriesRequest
        {
            From = Day, To = Day.AddHours(1), Series = [new SeriesSpec("Value", TrendAggregate.Avg)], Filter = Crit.Eq("Quality", Operand.Of(1)),
        }, p);
        Assert.Throws<KeelQueryException>(() => ClickHouse.BuildSeries(filtered, Context));

        // No read permission at all: 403.
        Assert.Throws<KeelForbiddenException>(() => ClickHouse.PlanSeries(R, Request(TimeSpan.FromHours(1)), As(R, SampleRoles.Sales)));
    }

    [Fact]
    public void Series_OnlyNumericMembers_ExceptCount_AndOnlyTelemetry()
    {
        Assert.Contains("not supported", Assert.Throws<KeelQueryException>(() =>
            ClickHouse.PlanSeries(R, Request(TimeSpan.FromHours(1), series: new SeriesSpec("Metric", TrendAggregate.Avg)), Operator)).Message);
        var count = ClickHouse.PlanSeries(R, Request(TimeSpan.FromHours(1), series: new SeriesSpec("Metric", TrendAggregate.Count)), Operator);
        Assert.Contains("count(t.`metric`)", ClickHouse.BuildSeries(count, Context).Sql);
        Assert.Throws<KeelQueryException>(() => ClickHouse.PlanSeries(R, Request(TimeSpan.FromHours(1), split: "Timestamp"), Operator));
        Assert.Throws<KeelQueryException>(() => ClickHouse.PlanSeries(Product.Descriptor, Request(TimeSpan.FromHours(1)), Admin(Product.Descriptor)));
        Assert.Throws<NotSupportedException>(() => Postgres.BuildSeries(ClickHouse.PlanSeries(R, Request(TimeSpan.FromHours(1)), Operator), Context));
    }

    // ----------------------------------------------------------------- JSON

    [Fact]
    public void Request_RoundTrips_AndRejectsUnknownInput()
    {
        var json = """{"from":"2026-12-04T00:00:00Z","to":"2026-12-05T00:00:00Z","bucket":"auto","points":120,"series":[{"field":"Value","fn":"last"}],"splitBy":"Metric","top":3,"filter":{"field":"Quality","op":"ge","value":1},"timeZone":"Europe/Istanbul"}""";
        var request = SeriesRequestJson.Parse(json);
        Assert.Equal(120, request.Points);
        Assert.Equal(3, request.Top);
        Assert.Equal(TrendAggregate.Last, Assert.Single(request.Series).Function);
        Assert.Equal("Last(Value)", request.Series[0].Label);
        Assert.Equal(request.Points, SeriesRequestJson.Parse(SeriesRequestJson.ToJson(request)).Points);
        Assert.Equal("Europe/Istanbul", SeriesRequestJson.Parse(SeriesRequestJson.ToJson(request)).TimeZone);

        Assert.Throws<CriteriaFormatException>(() => SeriesRequestJson.Parse("""{"nope":1}"""));
        Assert.Throws<CriteriaFormatException>(() => SeriesRequestJson.Parse("""{"series":[{"field":"Value","fn":"median"}]}"""));
        Assert.Throws<CriteriaFormatException>(() => SeriesRequestJson.Parse("""{"points":1}"""));
        Assert.Throws<CriteriaFormatException>(() => SeriesRequestJson.Parse("""{"points":5001}"""));
        Assert.Throws<CriteriaFormatException>(() => SeriesRequestJson.Parse("""{"top":21}"""));
        Assert.Throws<CriteriaFormatException>(() => SeriesRequestJson.Parse("""{"top":1,"top":2}"""));
        Assert.Throws<CriteriaFormatException>(() => SeriesRequestJson.Parse("""{"series":[{"field":"Value","fn":"avg","field":"X"}]}"""));
        var many = "{\"series\":[" + string.Join(",", Enumerable.Repeat("""{"field":"Value","fn":"avg"}""", 13)) + "]}";
        Assert.Throws<CriteriaFormatException>(() => SeriesRequestJson.Parse(many));
    }

    [Fact]
    public void Result_HasOneEntryPerBucket_GapsAreNull_OthersComeLast()
    {
        var plan = ClickHouse.PlanSeries(R, Request(TimeSpan.FromHours(4), "1h", "Metric"), Operator);
        var result = new SeriesResultWriter(plan, [TypedValue.String("temp"), TypedValue.String("hum")], truncated: true);
        // slot, other, key, count, Avg(Value)
        result.Add([TypedValue.Int64(0), TypedValue.Boolean(false), TypedValue.String("temp"), TypedValue.Int64(3), TypedValue.Double(20.5)]);
        result.Add([TypedValue.Int64(0), TypedValue.Boolean(true), TypedValue.Null(DataType.String), TypedValue.Int64(1), TypedValue.Double(1)]);
        result.Add([TypedValue.Int64(3), TypedValue.Boolean(false), TypedValue.String("temp"), TypedValue.Int64(2), TypedValue.Double(21)]);
        result.Add([TypedValue.Int64(2), TypedValue.Boolean(false), TypedValue.String("hum"), TypedValue.Int64(1), TypedValue.Double(40)]);
        result.Add([TypedValue.Int64(9), TypedValue.Boolean(false), TypedValue.String("temp"), TypedValue.Int64(1), TypedValue.Double(99)]); // off the grid
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer)) result.Write(w);
        using var doc = JsonDocument.Parse(buffer.WrittenMemory);
        var root = doc.RootElement;
        Assert.Equal("1h", root.GetProperty("bucket").GetString());
        Assert.Equal("UTC", root.GetProperty("timeZone").GetString());
        Assert.Equal(4, root.GetProperty("times").GetArrayLength());
        Assert.Equal(Day.ToUnixTimeMilliseconds(), root.GetProperty("times")[0].GetInt64());
        Assert.True(root.GetProperty("truncated").GetBoolean());
        var series = root.GetProperty("series").EnumerateArray().ToList();
        Assert.Equal(["temp", "hum", null], series.Select(s => s.GetProperty("key").ValueKind == JsonValueKind.Null ? null : s.GetProperty("key").GetString()));
        Assert.Equal([false, false, true], series.Select(s => s.GetProperty("other").GetBoolean()));
        Assert.Equal("[20.5,null,null,21]", series[0].GetProperty("values").GetProperty("Avg(Value)").GetRawText());
        Assert.Equal("[3,0,0,2]", series[0].GetProperty("count").GetRawText());
        Assert.Equal("[null,null,40,null]", series[1].GetProperty("values").GetProperty("Avg(Value)").GetRawText());
        Assert.Equal("[1,null,null,null]", series[2].GetProperty("values").GetProperty("Avg(Value)").GetRawText());
    }
}
