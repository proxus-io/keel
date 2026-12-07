namespace Keel.AspNetCore.Tests;

/// <summary><c>POST /api/telemetry/{entity}/series</c>, the <c>trendCharts</c> metadata and the Trends tab on the scope entity.</summary>
public sealed class TrendEndpointTests(ApiFixture api)
{
    private const string Ingest = $"/api/telemetry/{SensorReading.EntityId}";
    private const string Series = $"{Ingest}/series";

    private static string Body(DateTimeOffset from, DateTimeOffset to, string extra = "") =>
        $$"""{"from":"{{from:O}}","to":"{{to:O}}"{{extra}}}""";

    [Fact]
    public async Task Series_SplitsByMetric_WithGapsAndTenantIsolation()
    {
        var t = new Tenant(api);
        var tina = t.As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator);
        var device = Guid.CreateVersion7();
        var t0 = new DateTimeOffset(2026, 11, 10, 8, 0, 0, TimeSpan.Zero);
        var rows = $$"""
            [{"deviceId":"{{device}}","metric":"temperature","value":20,"quality":1,"timestamp":"{{t0.AddMinutes(5):O}}"},
             {"deviceId":"{{device}}","metric":"temperature","value":22,"quality":1,"timestamp":"{{t0.AddMinutes(10):O}}"},
             {"deviceId":"{{device}}","metric":"temperature","value":30,"quality":1,"timestamp":"{{t0.AddHours(2).AddMinutes(1):O}}"},
             {"deviceId":"{{device}}","metric":"humidity","value":40,"quality":1,"timestamp":"{{t0.AddMinutes(7):O}}"}]
            """;
        await (await tina.PostJson(Ingest, rows)).Json(HttpStatusCode.Accepted);

        var body = Body(t0, t0.AddHours(3), """
            ,"bucket":"1h","splitBy":"Metric","series":[{"field":"Value","fn":"avg"},{"field":"Value","fn":"max"}],
             "filter":{"field":"DeviceId","op":"eq","value":"DEVICE"}
            """.Replace("DEVICE", device.ToString(), StringComparison.Ordinal));
        var result = await (await tina.PostJson(Series, body)).Json();
        Assert.Equal("1h", result.GetProperty("bucket").GetString());
        Assert.Equal("UTC", result.GetProperty("timeZone").GetString());
        Assert.Equal(3, result.GetProperty("times").GetArrayLength());
        var series = result.GetProperty("series").EnumerateArray().ToList();
        Assert.Equal(["temperature", "humidity"], series.Select(s => s.GetProperty("key").GetString()));
        Assert.Equal("[21,null,30]", series[0].GetProperty("values").GetProperty("Avg(Value)").GetRawText());
        Assert.Equal("[22,null,30]", series[0].GetProperty("values").GetProperty("Max(Value)").GetRawText());
        Assert.Equal("[1,0,0]", series[1].GetProperty("count").GetRawText());

        var other = new Tenant(api).As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator);
        var none = await (await other.PostJson(Series, body)).Json();
        Assert.Equal(0, none.GetProperty("series").GetArrayLength());
    }

    [Fact]
    public async Task Series_ValidatesTheRequest_AndRequiresRead()
    {
        var t = new Tenant(api);
        var tina = t.As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator);
        var viewer = t.As(Guid.CreateVersion7(), SampleRoles.Viewer);
        var now = DateTimeOffset.UtcNow;
        const string values = ""","series":[{"field":"Value","fn":"avg"}]""";
        await (await tina.PostJson(Series, """{"series":[{"field":"Value","fn":"avg"}]}""")).Problem(HttpStatusCode.BadRequest); // from/to required
        await (await tina.PostJson(Series, Body(now.AddDays(-400), now, values))).Problem(HttpStatusCode.BadRequest);         // > 366 days
        await (await tina.PostJson(Series, Body(now.AddDays(-1), now, values + ""","bucket":"7m" """))).Problem(HttpStatusCode.BadRequest);
        await (await tina.PostJson(Series, Body(now.AddDays(-30), now, values + ""","bucket":"1s" """))).Problem(HttpStatusCode.BadRequest); // > 5000 buckets
        await (await tina.PostJson(Series, Body(now.AddDays(-1), now, ""","series":[{"field":"Metric","fn":"avg"}]"""))).Problem(HttpStatusCode.BadRequest);
        await (await tina.PostJson(Series, Body(now.AddDays(-1), now, values + ""","timeZone":"Mars/Olympus" """))).Problem(HttpStatusCode.BadRequest);
        await (await tina.PostJson(Series, Body(now.AddDays(-1), now, values + ""","extra":1"""))).Problem(HttpStatusCode.BadRequest);
        var unknown = await (await tina.PostJson(Series, Body(now.AddDays(-1), now, ""","series":[{"field":"Nope","fn":"avg"}]"""))).Problem(HttpStatusCode.BadRequest);
        Assert.Contains("Nope", unknown);
        await (await viewer.PostJson(Series, Body(now.AddDays(-1), now, values))).Problem(HttpStatusCode.Forbidden);
        await (await tina.PostJson($"/api/telemetry/{Device.EntityId}/series", Body(now.AddDays(-1), now, values))).Problem(HttpStatusCode.BadRequest);

        // auto bucket: 24h at 300 points ⇒ 5m
        var auto = await (await tina.PostJson(Series, Body(now.AddDays(-1), now, values + ""","timeZone":"Europe/Istanbul" """))).Json();
        Assert.Equal("5m", auto.GetProperty("bucket").GetString());
        Assert.Equal("Europe/Istanbul", auto.GetProperty("timeZone").GetString());
    }

    [Fact]
    public async Task Meta_DescribesTrendCharts_AndTheTrendsTabOnTheDevice()
    {
        var meta = await (await api.Client(Guid.CreateVersion7(), Guid.CreateVersion7(), SampleRoles.TelemetryOperator).GetAsync("/api/meta")).Json();
        JsonElement Entity(string id) => meta.GetProperty("entities").EnumerateArray().Single(e => e.GetProperty("id").GetString() == id);
        var chart = Assert.Single(Entity(SensorReading.EntityId).GetProperty("trendCharts").EnumerateArray());
        Assert.Equal("Values", chart.GetProperty("name").GetString());
        Assert.Equal(["Value"], chart.GetProperty("members").EnumerateArray().Select(m => m.GetString()));
        Assert.Equal(("avg", true, "24h"), (chart.GetProperty("aggregate").GetString(), chart.GetProperty("envelope").GetBoolean(),
            chart.GetProperty("defaultRange").GetString()));
        Assert.Equal(("Metric", "DeviceId", Device.EntityId), (chart.GetProperty("splitBy").GetString(), chart.GetProperty("scope").GetString(),
            chart.GetProperty("scopeEntity").GetString()));

        static IEnumerable<JsonElement> Nodes(JsonElement node)
        {
            yield return node;
            if (node.TryGetProperty("children", out var children))
                foreach (var c in children.EnumerateArray())
                    foreach (var d in Nodes(c)) yield return d;
        }
        var ids = Nodes(Entity(Device.EntityId).GetProperty("detailView").GetProperty("layout")).Select(n => n.GetProperty("id").GetString()).ToList();
        Assert.Contains("tab:Trends", ids);
        Assert.Contains("panel:trends", ids);

        // A role that cannot read the readings gets neither the chart entity nor the Trends tab on the device.
        var viewer = await (await api.Client(Guid.CreateVersion7(), Guid.CreateVersion7(), SampleRoles.Viewer).GetAsync("/api/meta")).Json();
        var device = viewer.GetProperty("entities").EnumerateArray().FirstOrDefault(e => e.GetProperty("id").GetString() == Device.EntityId);
        if (device.ValueKind == JsonValueKind.Object)
            Assert.DoesNotContain("panel:trends", Nodes(device.GetProperty("detailView").GetProperty("layout")).Select(n => n.GetProperty("id").GetString()));
    }
}
