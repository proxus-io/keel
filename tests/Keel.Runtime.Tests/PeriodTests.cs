using Keel.Runtime.Evaluation;
using Keel.Runtime.Json;
using Keel.Runtime.Time;

namespace Keel.Runtime.Tests;

/// <summary>Relative periods (<c>inPeriod</c>) and the anchor zone of <c>today</c>: bounds per token, DST weeks, wire format, SQL and the
/// in-memory evaluator.</summary>
public sealed class PeriodTests
{
    private static readonly TimeZoneInfo Berlin = Zone("Europe/Berlin");
    private static readonly TimeZoneInfo Chicago = Zone("America/Chicago");
    private static readonly TimeZoneInfo Tokyo = Zone("Asia/Tokyo");
    private static readonly TimeZoneInfo Istanbul = Zone("Europe/Istanbul");
    private static readonly EntityDescriptor P = Product.Descriptor;

    private static TimeZoneInfo Zone(string id) => KeelTimeZones.Find(id) ?? throw new InvalidOperationException(id);

    private static DateTimeOffset Utc(int y, int m, int d, int h = 0, int min = 0) => new(y, m, d, h, min, 0, TimeSpan.Zero);

    private static (DateOnly, DateOnly) Days(DatePeriod p, TimeZoneInfo zone, DateTimeOffset now, DayOfWeek week = DayOfWeek.Monday, int n = 0) =>
        PeriodRange.Days(p, n, new TimeAnchor(zone, week), now);

    private static DateOnly D(int y, int m, int d) => new(y, m, d);

    [Fact]
    public void Today_IsTheLocalDateOfTheAnchorZone_AtBoundaryInstants()
    {
        // 2026-12-04 14:59:59Z is 23:59:59 in Tokyo (+09), 15:00Z is already the 5th there; Chicago (-06) is still the 4th.
        var beforeTokyoMidnight = new DateTimeOffset(2026, 12, 4, 14, 59, 59, TimeSpan.Zero);
        var tokyoMidnight = Utc(2026, 12, 4, 15);
        Assert.Equal(D(2026, 12, 4), Context(beforeTokyoMidnight, Tokyo).Today);
        Assert.Equal(D(2026, 12, 5), Context(tokyoMidnight, Tokyo).Today);
        Assert.Equal(D(2026, 12, 4), Context(tokyoMidnight, Chicago).Today);
        // Chicago midnight of the 5th = 06:00Z.
        Assert.Equal(D(2026, 12, 4), Context(Utc(2026, 12, 5, 5, 59), Chicago).Today);
        Assert.Equal(D(2026, 12, 5), Context(Utc(2026, 12, 5, 6), Chicago).Today);
        // DateTime today = the UTC instant of the local midnight.
        Assert.Equal(Utc(2026, 12, 4, 15), Context(tokyoMidnight, Tokyo).TodayStartUtc);
        Assert.Equal(Utc(2026, 12, 4, 6), Context(tokyoMidnight, Chicago).TodayStartUtc);
        Assert.Equal(Utc(2026, 12, 4), new CriteriaContext(UserId, Tenant, tokyoMidnight).TodayStartUtc); // default anchor: UTC
    }

    private static CriteriaContext Context(DateTimeOffset now, TimeZoneInfo zone, DayOfWeek week = DayOfWeek.Monday) =>
        new(UserId, Tenant, now) { Time = new TimeAnchor(zone, week) };

    [Fact]
    public void EveryToken_HasTheDocumentedLocalDays()
    {
        var now = Utc(2026, 5, 13, 12); // Wednesday 13 May 2026 (Q2)
        Assert.Equal((D(2026, 5, 13), D(2026, 5, 14)), Days(DatePeriod.Today, Istanbul, now));
        Assert.Equal((D(2026, 5, 12), D(2026, 5, 13)), Days(DatePeriod.Yesterday, Istanbul, now));
        Assert.Equal((D(2026, 5, 14), D(2026, 5, 15)), Days(DatePeriod.Tomorrow, Istanbul, now));
        Assert.Equal((D(2026, 5, 11), D(2026, 5, 18)), Days(DatePeriod.ThisWeek, Istanbul, now));
        Assert.Equal((D(2026, 5, 4), D(2026, 5, 11)), Days(DatePeriod.LastWeek, Istanbul, now));
        Assert.Equal((D(2026, 5, 18), D(2026, 5, 25)), Days(DatePeriod.NextWeek, Istanbul, now));
        Assert.Equal((D(2026, 5, 10), D(2026, 5, 17)), Days(DatePeriod.ThisWeek, Istanbul, now, DayOfWeek.Sunday));
        Assert.Equal((D(2026, 5, 9), D(2026, 5, 16)), Days(DatePeriod.ThisWeek, Istanbul, now, DayOfWeek.Saturday));
        Assert.Equal((D(2026, 5, 1), D(2026, 6, 1)), Days(DatePeriod.ThisMonth, Istanbul, now));
        Assert.Equal((D(2026, 4, 1), D(2026, 5, 1)), Days(DatePeriod.LastMonth, Istanbul, now));
        Assert.Equal((D(2026, 4, 1), D(2026, 7, 1)), Days(DatePeriod.ThisQuarter, Istanbul, now));
        Assert.Equal((D(2026, 1, 1), D(2026, 4, 1)), Days(DatePeriod.LastQuarter, Istanbul, now));
        Assert.Equal((D(2026, 1, 1), D(2027, 1, 1)), Days(DatePeriod.ThisYear, Istanbul, now));
        Assert.Equal((D(2025, 1, 1), D(2026, 1, 1)), Days(DatePeriod.LastYear, Istanbul, now));
        Assert.Equal((D(2026, 4, 14), D(2026, 5, 14)), Days(DatePeriod.LastNDays, Istanbul, now, n: 30)); // includes today
        Assert.Equal((D(2026, 5, 14), D(2026, 5, 21)), Days(DatePeriod.NextNDays, Istanbul, now, n: 7)); // from tomorrow
        Assert.Equal((D(2025, 10, 1), D(2026, 1, 1)), Days(DatePeriod.LastQuarter, Istanbul, Utc(2026, 1, 2)));
    }

    [Fact]
    public void DateTimeBounds_AreLocalMidnights_AcrossDst()
    {
        // Berlin springs forward on Sunday 2026-03-29: the Monday week holding it is 167 hours long.
        var berlin = Range(DatePeriod.ThisWeek, Berlin, Utc(2026, 3, 26, 12));
        Assert.Equal((Utc(2026, 3, 22, 23), Utc(2026, 3, 29, 22)), berlin);
        Assert.Equal(TimeSpan.FromHours(167), berlin.High - berlin.Low);
        // ... and falls back on Sunday 2026-10-25: 169 hours.
        var autumn = Range(DatePeriod.ThisWeek, Berlin, Utc(2026, 10, 22, 12));
        Assert.Equal(TimeSpan.FromHours(169), autumn.High - autumn.Low);
        // Chicago springs forward on Sunday 2026-03-08; a Sunday week starting that day is 167 hours.
        var chicago = Range(DatePeriod.ThisWeek, Chicago, Utc(2026, 3, 10, 12), DayOfWeek.Sunday);
        Assert.Equal((Utc(2026, 3, 8, 6), Utc(2026, 3, 15, 5)), chicago);
        // Istanbul has no DST (+03 all year): every week is 168 hours.
        var istanbul = Range(DatePeriod.LastWeek, Istanbul, Utc(2026, 3, 31, 12));
        Assert.Equal((Utc(2026, 3, 22, 21), Utc(2026, 3, 29, 21)), istanbul);
        // Today in Tokyo across the day line.
        Assert.Equal((Utc(2026, 12, 4, 15), Utc(2026, 12, 5, 15)), Range(DatePeriod.Today, Tokyo, Utc(2026, 12, 4, 15)));
    }

    private static (DateTimeOffset Low, DateTimeOffset High) Range(DatePeriod p, TimeZoneInfo zone, DateTimeOffset now, DayOfWeek week = DayOfWeek.Monday)
    {
        var field = new FieldResolver(Registry).Resolve(P, "UpdatedAt", null, FieldUsage.Filter);
        var (low, high) = PeriodRange.Resolve(new PeriodNode("UpdatedAt", p), field, Context(now, zone, week));
        return (low.AsDateTime, high.AsDateTime);
    }

    [Fact]
    public void SkippedMidnight_MovesToTheFirstValidTime()
    {
        // Santiago (Chile) springs forward at local midnight on 2026-09-06: the day starts at 01:00 local (-03) = 04:00Z.
        var santiago = Zone("America/Santiago");
        Assert.Equal(Utc(2026, 9, 6, 4), KeelTimeZones.StartOfDay(D(2026, 9, 6), santiago));
    }

    [Theory]
    [InlineData("""{"field":"ReleasedOn","op":"inPeriod","period":"thisWeek"}""")]
    [InlineData("""{"field":"UpdatedAt","op":"inPeriod","period":"lastNDays","days":30}""")]
    public void Json_RoundTrips(string json) => Assert.Equal(json, CriteriaJson.ToJson(CriteriaJson.Parse(json)));

    [Theory]
    [InlineData("""{"field":"ReleasedOn","op":"inPeriod"}""", "requires 'period'")]
    [InlineData("""{"field":"ReleasedOn","op":"inPeriod","period":"fortnight"}""", "Unknown period")]
    [InlineData("""{"field":"ReleasedOn","op":"inPeriod","period":"lastNDays"}""", "requires 'days'")]
    [InlineData("""{"field":"ReleasedOn","op":"inPeriod","period":"lastNDays","days":0}""", "from 1 to 3660")]
    [InlineData("""{"field":"ReleasedOn","op":"inPeriod","period":"lastNDays","days":3661}""", "from 1 to 3660")]
    [InlineData("""{"field":"ReleasedOn","op":"inPeriod","period":"lastNDays","days":1.5}""", "from 1 to 3660")]
    [InlineData("""{"field":"ReleasedOn","op":"inPeriod","period":"today","days":2}""", "takes no 'days'")]
    [InlineData("""{"field":"ReleasedOn","op":"eq","period":"today"}""", "'inPeriod' only")]
    [InlineData("""{"field":"ReleasedOn","op":"inPeriod","period":"today","value":1}""", "allows only")]
    public void Json_RejectsMalformedPeriods(string json, string message) =>
        Assert.Contains(message, Assert.Throws<CriteriaFormatException>(() => CriteriaJson.Parse(json)).Message);

    [Fact]
    public void Sql_IsAHalfOpenRange_WithTheAnchorsBounds()
    {
        var ctx = Context(Utc(2026, 12, 4, 15), Tokyo); // Saturday 5 December in Tokyo
        var spec = Postgres.BuildRows(P, new QueryRequest
        {
            Filter = Crit.And(Crit.InPeriod("ReleasedOn", DatePeriod.ThisWeek), Crit.InPeriod("UpdatedAt", DatePeriod.Today)),
            Select = ["Name"],
        }, Admin(P), ctx);
        Assert.Contains("""(t."released_on" >= $2 AND t."released_on" < $3) AND (t."updated_at" >= $4 AND t."updated_at" < $5)""", spec.Sql);
        Assert.Equal([D(2026, 11, 30), D(2026, 12, 7)], spec.Parameters.Skip(1).Take(2).Select(p => p.Value.AsDate));
        Assert.Equal([Utc(2026, 12, 4, 15), Utc(2026, 12, 5, 15)], spec.Parameters.Skip(3).Take(2).Select(p => p.Value.AsDateTime));

        var ch = ClickHouse.BuildRows(SensorReading.Descriptor, new QueryRequest
        {
            Filter = Crit.InPeriod("Timestamp", DatePeriod.Yesterday), From = Utc(2026, 12, 1), To = Utc(2026, 12, 6),
        }, Admin(SensorReading.Descriptor), ctx);
        Assert.Contains("t.`timestamp` >= {p", ch.Sql);
        Assert.Contains(ch.Parameters, p => p.DataType == DataType.DateTime && p.Value.AsDateTime == Utc(2026, 12, 3, 15));
    }

    [Fact]
    public void Validation_RejectsNonDateMembers() =>
        Assert.Contains("'inPeriod' is not supported",
            Assert.Throws<KeelQueryException>(() => Postgres.BuildRows(P, new QueryRequest { Filter = Crit.InPeriod("Name", DatePeriod.Today) }, Admin(P), TestModel.Context))
                .Message);

    [Fact]
    public void Evaluator_MatchesSqlSemantics()
    {
        var ctx = Context(Utc(2026, 12, 4, 15), Tokyo); // 5 Dec in Tokyo
        var eval = new CriteriaEvaluator(Registry, ctx);
        object?[] Row(DateOnly? released, DateTimeOffset? updated)
        {
            var row = new object?[P.Members.Count];
            row[P.FindMember("ReleasedOn")!.Index] = released;
            row[P.FindMember("UpdatedAt")!.Index] = updated;
            return row;
        }
        var today = Crit.InPeriod("UpdatedAt", DatePeriod.Today);
        Assert.True(eval.Evaluate(P, today, Row(null, Utc(2026, 12, 4, 15))));      // local midnight: included
        Assert.False(eval.Evaluate(P, today, Row(null, Utc(2026, 12, 4, 14, 59))));  // 23:59 the day before
        Assert.False(eval.Evaluate(P, today, Row(null, Utc(2026, 12, 5, 15))));      // next midnight: excluded
        Assert.Null(eval.Evaluate(P, today, Row(null, null)));                        // NULL member: UNKNOWN
        var last7 = Crit.InPeriod("ReleasedOn", DatePeriod.LastNDays, 7);
        Assert.True(eval.Evaluate(P, last7, Row(D(2026, 11, 29), null)));
        Assert.False(eval.Evaluate(P, last7, Row(D(2026, 11, 28), null)));
        Assert.True(eval.Evaluate(P, Crit.Lt("ReleasedOn", Operand.Var(CriteriaVariables.Today)), Row(D(2026, 12, 4), null)));
    }
}
