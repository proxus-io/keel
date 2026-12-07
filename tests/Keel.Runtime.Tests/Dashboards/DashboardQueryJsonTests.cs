using System.Buffers;
using System.Text;
using System.Text.Json;
using Keel.Runtime.Dashboards.Query;
using Keel.Runtime.I18n;

namespace Keel.Runtime.Tests.Dashboards;

/// <summary>Request parsing, variable substitution, inner-call building (dedupe keys) and frame shaping of the dashboard query batch.</summary>
public sealed class DashboardQueryJsonTests
{
    private static DashboardQueryRequest Parse(string json) => DashboardQueryJson.Parse(Encoding.UTF8.GetBytes(json));

    private static WidgetQuery Query(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return WidgetQueryJson.Parse(doc.RootElement.Clone());
    }

    private static string Substitute(string criteria, Func<string, string?, IReadOnlyList<string>?> values, EntityDescriptor? entity = null)
    {
        using var doc = JsonDocument.Parse(criteria);
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer)) DashboardParams.Write(w, doc.RootElement, entity ?? Product.Descriptor, Registry, (p, e) => values(p, e));
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    [Fact]
    public void Envelope_IsStrict()
    {
        var r = Parse("""{"time":{"from":"now-6h","zone":"utc"},"variables":{"m":["a","b"]},"context":{"entity":"X","id":"0195a4b0-0000-7000-8000-000000000001"},"queries":[{"widget":"w1","width":640,"query":{"ref":"A","source":"entity","entity":"E"}}]}""");
        Assert.Equal("now-6h", r.Time.From);
        Assert.Equal(["a", "b"], r.Variables["m"]);
        Assert.Equal("A", Assert.Single(r.Queries).Ref);
        Assert.Equal(640, r.Queries[0].Width);
        foreach (var bad in new[]
        {
            """{"time":{"from":"now"}}""",
            """{"time":{"from":"now"},"queries":[],"extra":1}""",
            """{"time":{"from":"now"},"queries":[{"query":{}}]}""",
            """{"time":{"from":"now","from":"now"},"queries":[]}""",
            """{"time":{"from":"now"},"variables":{"m":"x"},"queries":[]}""",
            """{"time":{"from":"now"},"context":{"entity":"X","id":"nope"},"queries":[]}""",
            "[]",
        })
            Assert.Throws<KeelQueryException>(() => Parse(bad));
        var many = "{\"time\":{\"from\":\"now\"},\"queries\":[" + string.Join(',', Enumerable.Repeat("""{"widget":"w","query":{}}""", 65)) + "]}";
        Assert.Contains("64", Assert.Throws<KeelQueryException>(() => Parse(many)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WidgetQueries_AllowOnlyTheirSourcesProperties()
    {
        var q = Query("""{"ref":"A","source":"entity","entity":"E","groupBy":"Status","aggregates":[{"fn":"count"},{"field":"Price","fn":"sum"}],"compare":true,"timeField":"UpdatedAt"}""");
        Assert.Equal(WidgetQuerySource.Entity, q.Source);
        Assert.Equal(2, q.Aggregates.Count);
        var latest = Query("""{"ref":"B","source":"latest","entity":"D","ids":{"param":"machine"},"within":"1h","live":{"mode":"last","maxHz":2}}""");
        Assert.Equal("machine", latest.Ids!.Param);
        Assert.Equal("last", latest.LiveMode);
        foreach (var bad in new[]
        {
            """{"ref":"A","source":"entity","entity":"E","splitBy":"X"}""",       // telemetry-only property
            """{"ref":"A","source":"telemetry","entity":"E","series":[]}""",       // no series
            """{"ref":"A","source":"telemetry","entity":"E","series":[{"field":"V","fn":"median"}]}""",
            """{"ref":"A","source":"alarms","minSeverity":"high"}""",
            """{"ref":"A","source":"entity","entity":"E","take":5000}""",
            """{"source":"entity","entity":"E"}""",
            """{"ref":"A","source":"sql"}""",
            """{"ref":"A","source":"objectSeries","entity":"D","series":[{"field":"T","fn":"avg"}]}""",
        })
            Assert.Throws<KeelQueryException>(() => Query(bad));
    }

    [Fact]
    public void Variables_InTakesTheList_SingleOpsTheFirst_EmptyMatchesNothing_AllRemovesTheCondition()
    {
        IReadOnlyList<string>? Values(string p, string? _) => p switch
        {
            "status" => ["Active", "Draft"],
            "stock" => ["5"],
            "none" => [],
            "all" => [DashboardQueryLimits.AllMarker],
            _ => null,
        };
        Assert.Equal("""{"field":"Status","op":"in","values":["Active","Draft"]}""",
            Substitute("""{"field":"Status","op":"in","param":"status"}""", Values));
        Assert.Equal("""{"and":[{"field":"Stock","op":"lt","value":5},{"field":"Status","op":"eq","value":"Active"}]}""",
            Substitute("""{"and":[{"field":"Stock","op":"lt","param":"stock"},{"field":"Status","op":"eq","param":"status"}]}""", Values));
        Assert.Equal("""{"not":{"const":false}}""", Substitute("""{"not":{"field":"Status","op":"in","param":"none"}}""", Values));
        Assert.Equal("""{"const":false}""", Substitute("""{"field":"Status","op":"in","param":"unknown"}""", Values));
        Assert.Equal("""{"or":[{"const":true},{"field":"Name","op":"eq","value":"x"}]}""",
            Substitute("""{"or":[{"field":"Status","op":"in","param":"all"},{"field":"Name","op":"eq","value":"x"}]}""", Values));
        Assert.Throws<KeelQueryException>(() => Substitute("""{"field":"Stock","op":"between","param":"stock"}""", Values));
        Assert.Throws<KeelQueryException>(() => Substitute("""{"field":"Stock","op":"eq","param":"stock","value":1}""", Values));
    }

    [Fact]
    public void ObjectVariables_AreReportedWithTheirEntity_AndGetTheReadableValues()
    {
        using var doc = JsonDocument.Parse("""{"and":[{"field":"CategoryId","op":"in","param":"cat"},{"field":"Id","op":"eq","param":"this"},{"field":"Name","op":"eq","param":"text"}]}""");
        var usages = new List<ParamUsage>();
        DashboardParams.CollectUsages(doc.RootElement, Product.Descriptor, Registry, usages);
        Assert.Equal([new ParamUsage("cat", Category.EntityId), new ParamUsage("this", Product.EntityId)], usages);
        var asked = new List<(string, string?)>();
        Substitute(doc.RootElement.GetRawText(), (p, e) =>
        {
            asked.Add((p, e));
            return ["x"];
        });
        Assert.Equal([("cat", Category.EntityId), ("this", Product.EntityId), ("text", null)], asked);
    }

    private static readonly DashboardRange Range = new(new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero),
        new DateTimeOffset(2026, 12, 8, 0, 0, 0, TimeSpan.Zero), "UTC");

    [Fact]
    public void EntityCalls_RestrictTheTimeFieldHalfOpen_AndDedupeByKey()
    {
        var q = Query("""{"ref":"A","source":"entity","entity":"E","timeField":"UpdatedAt","filter":{"field":"Status","op":"in","param":"s"},"take":50}""");
        var call = DashboardInnerCalls.Entity(q, Product.Descriptor, Registry, Range, ZoneArgs.Of("utc"), (_, _) => ["Active"]);
        var body = Encoding.UTF8.GetString(call.Body!);
        Assert.Equal($"/api/data/{Product.EntityId}/query", call.Path);
        Assert.Contains("""{"field":"UpdatedAt","op":"ge","value":"2026-12-07T00:00:00.0000000Z"}""", body, StringComparison.Ordinal);
        Assert.Contains("""{"field":"UpdatedAt","op":"lt","value":"2026-12-08T00:00:00.0000000Z"}""", body, StringComparison.Ordinal);
        Assert.Contains("\"take\":50", body, StringComparison.Ordinal);
        Assert.Contains("\"zoneMode\":\"utc\"", body, StringComparison.Ordinal);
        var again = DashboardInnerCalls.Entity(q with { Ref = "B" }, Product.Descriptor, Registry, Range, ZoneArgs.Of("utc"), (_, _) => ["Active"]);
        Assert.Equal(call.Key, again.Key);
        var other = DashboardInnerCalls.Entity(q, Product.Descriptor, Registry, Range.Previous, ZoneArgs.Of("utc"), (_, _) => ["Active"]);
        Assert.NotEqual(call.Key, other.Key);
        // Date members: local days; totals of count only ask one count aggregate.
        var dates = Query("""{"ref":"A","source":"entity","entity":"E","timeField":"ReleasedOn","aggregates":[{"fn":"count"}]}""");
        var totals = Encoding.UTF8.GetString(DashboardInnerCalls.Entity(dates, Product.Descriptor, Registry, Range, ZoneArgs.Of(null), (_, _) => null).Body!);
        Assert.Contains("""{"field":"ReleasedOn","op":"lt","value":"2026-12-08"}""", totals, StringComparison.Ordinal);
        Assert.Contains("""{"field":"Id","fn":"count"}""", totals, StringComparison.Ordinal);
        Assert.DoesNotContain("zoneMode", totals, StringComparison.Ordinal); // business is the list API's default
    }

    [Fact]
    public void SeriesCalls_TakeTheWidthAsPoints()
    {
        var q = Query("""{"ref":"A","source":"telemetry","entity":"T","series":[{"field":"Value","fn":"avg"}],"splitBy":"Metric","top":3,"bucket":"auto"}""");
        var body = Encoding.UTF8.GetString(DashboardInnerCalls.Telemetry(q, SensorReading.Descriptor, Registry, Range, ZoneArgs.Of("Europe/Istanbul"), 800, (_, _) => null).Body!);
        Assert.Contains("\"points\":800", body, StringComparison.Ordinal);
        Assert.Contains("\"timeZone\":\"Europe/Istanbul\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain("bucket", body, StringComparison.Ordinal);
        Assert.Equal(5000, DashboardInnerCalls.Points(100_000));
        Assert.Equal(300, DashboardInnerCalls.Points(null));
        var alarms = DashboardInnerCalls.Alarms(Query("""{"ref":"A","source":"alarms","state":"unacknowledged","minSeverity":"warning","take":5}"""), null);
        Assert.Equal("?state=active%2Ccleared&severity=warning%2Ccritical&take=5", alarms.Query);
    }

    [Fact]
    public void Frames_RowsGroupsSeriesAndLatest()
    {
        var frames = new DashboardFrames(Registry, TextSource.Invariant);
        var rowsQuery = Query("""{"ref":"A","source":"entity","entity":"E","select":["Name","Price","CategoryId","UpdatedAt"]}""");
        using var rows = JsonDocument.Parse("""{"rows":[{"Name":"A","Price":1.5,"CategoryId":null,"UpdatedAt":"2026-12-07T01:00:00Z"}],"next":"c"}""");
        var frame = frames.Rows(rows.RootElement, rowsQuery, Product.Descriptor);
        Assert.True(frame.Truncated);
        Assert.Equal(["string", "number", "id", "time"], frame.Fields.Select(f => f.Type.ToString().ToLowerInvariant()));
        Assert.Equal(Category.EntityId, frame.Fields[2].Entity);
        Assert.Equal(new DateTimeOffset(2026, 12, 7, 1, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds(), frame.Fields[3].Values[0]);

        var groupQuery = Query("""{"ref":"A","source":"entity","entity":"E","groupBy":"Status","aggregates":[{"fn":"count"},{"field":"Price","fn":"sum"}]}""");
        using var groups = JsonDocument.Parse("""{"groups":[{"key":"Active","count":2,"aggregates":{"Sum(Price)":3}},{"key":"Draft","count":1,"aggregates":{"Sum(Price)":null}}],"truncated":false}""");
        var g = frames.Groups(groups.RootElement, groupQuery, Product.Descriptor);
        Assert.Equal(["Status", "count", "Sum(Price)"], g.Fields.Select(f => f.Name));
        Assert.Equal([3.0, null], g.Fields[2].Values);
        // Without a count aggregate a sum is the only value (no implicit count field).
        var sumOnly = Query("""{"ref":"A","source":"entity","entity":"E","groupBy":"Status","aggregates":[{"field":"Price","fn":"sum"}]}""");
        Assert.Equal(["Status", "Sum(Price)"], frames.Groups(groups.RootElement, sumOnly, Product.Descriptor).Fields.Select(f => f.Name));
        using var totals = JsonDocument.Parse("""{"groups":[{"count":4,"aggregates":{"Sum(Price)":7.5}}],"truncated":false}""");
        Assert.Equal(7.5, DashboardFrames.Previous(totals.RootElement)["Sum(Price)"]);

        var seriesQuery = Query("""{"ref":"A","source":"telemetry","entity":"T","series":[{"field":"Value","fn":"avg"}],"splitBy":"Metric"}""");
        using var series = JsonDocument.Parse("""{"times":[1000,2000],"splitBy":"Metric","truncated":true,"series":[{"key":"temp","other":false,"count":[1,0],"values":{"Avg(Value)":[1.5,null]}},{"key":null,"other":true,"count":[1,1],"values":{"Avg(Value)":[2,3]}}]}""");
        var s = frames.Series(series.RootElement, seriesQuery, SensorReading.Descriptor, objectSeries: false);
        Assert.Equal("time", s.Fields[0].Name);
        Assert.Equal([1000L, 2000L], s.Fields[0].Values);
        Assert.Equal(["temp", DashboardFrames.OtherSeries], s.Fields.Skip(1).Select(f => f.Series));
        Assert.True(s.Truncated);

        var latestQuery = Query("""{"ref":"A","source":"latest","entity":"D","ids":["0195a4b0-0000-7000-8000-000000000001"]}""");
        var a = Guid.Parse("0195a4b0-0000-7000-8000-000000000001");
        using var latest = JsonDocument.Parse("""{"items":[{"id":"0195a4b0-0000-7000-8000-000000000001","values":{"Temperature":{"value":21.5,"time":"2026-12-07T01:00:00Z"},"Humidity":null}}]}""");
        var l = frames.Latest(latest.RootElement, latestQuery, Device.Descriptor, [a, Guid.CreateVersion7()]);
        Assert.Equal(["id", "Temperature", "Temperature.time", "Humidity", "Humidity.time"], l.Fields.Select(f => f.Name));
        Assert.Single(l.Fields[0].Values);
        Assert.Equal(21.5, l.Fields[1].Values[0]);
        Assert.Null(l.Fields[3].Values[0]);
    }

    [Fact]
    public void Results_WriteTheWireShape()
    {
        var frame = new DataFrame { Previous = new() { ["count"] = 3 } };
        frame.Add(new FrameField("count", FrameFieldType.Number)).Values.Add(4.0);
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartArray();
            DashboardQueryResult.Success("w", "A", frame).Write(w);
            DashboardQueryResult.Deny("w", "B").Write(w);
            DashboardQueryResult.Fail("w", "C", "invalid", "Bad.").Write(w);
            w.WriteEndArray();
        }
        Assert.Equal("""[{"widget":"w","ref":"A","status":"ok","frame":{"fields":[{"name":"count","type":"number","values":[4]}],"previous":{"count":3}}},{"widget":"w","ref":"B","status":"forbidden"},{"widget":"w","ref":"C","status":"error","code":"invalid","message":"Bad."}]""",
            Encoding.UTF8.GetString(buffer.WrittenSpan));
    }
}
