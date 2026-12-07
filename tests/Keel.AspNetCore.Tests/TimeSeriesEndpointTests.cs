using System.Globalization;

namespace Keel.AspNetCore.Tests;

/// <summary>
/// Time-series properties of objects (<c>[TimeSeries]</c> on Device, bound to SensorReading by DeviceId and the Metric tag):
/// <c>POST /api/data/{entity}/{id}/series/query</c>, <c>POST /api/series/latest</c>, the <c>series</c> metadata, the Series tab and
/// <c>keel_timeseries</c>.
/// </summary>
public sealed class TimeSeriesEndpointTests(ApiFixture api)
{
    private const string Ingest = $"/api/telemetry/{SensorReading.EntityId}";
    private static readonly DateTimeOffset T0 = new(2026, 11, 12, 8, 0, 0, TimeSpan.Zero);

    private static string Query(Guid device) => $"/api/data/{Device.EntityId}/{device}/series/query";

    private static string Body(string series, string extra = "") =>
        $$"""{"from":"{{T0:O}}","to":"{{T0.AddHours(3):O}}","bucket":"1h","series":{{series}}{{extra}}}""";

    /// <summary>A tenant with one device (created by an administrator) and readings of two metrics plus a second, foreign device.</summary>
    private async Task<(Tenant Tenant, Guid Device, Guid Other)> SeedAsync()
    {
        var t = new Tenant(api);
        var admin = t.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        var warehouse = (await (await admin.PostJson($"/api/data/{Warehouse.EntityId}", """{"name":"W","code":"W1"}""")).Json(HttpStatusCode.Created))
            .GetProperty("Id").GetGuid();
        async Task<Guid> DeviceAsync(string name) =>
            (await (await admin.PostJson($"/api/data/{Device.EntityId}", $$"""{"name":"{{name}}","serialNumber":"S","warehouseId":"{{warehouse}}"}"""))
                .Json(HttpStatusCode.Created)).GetProperty("Id").GetGuid();
        var device = await DeviceAsync("D1");
        var other = await DeviceAsync("D2");
        string Row(Guid d, string metric, double v, DateTimeOffset at) =>
            $$"""{"deviceId":"{{d}}","metric":"{{metric}}","value":{{v.ToString(CultureInfo.InvariantCulture)}},"quality":1,"timestamp":"{{at:O}}"}""";
        var rows = new[]
        {
            Row(device, "temperature", 20, T0.AddMinutes(5)), Row(device, "temperature", 22, T0.AddMinutes(10)),
            Row(device, "temperature", 30, T0.AddHours(2).AddMinutes(1)), Row(device, "humidity", 40, T0.AddMinutes(7)),
            Row(device, "humidity", 45, T0.AddHours(2).AddMinutes(30)), Row(other, "temperature", 99, T0.AddMinutes(5)),
        };
        await (await t.As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator).PostJson(Ingest, "[" + string.Join(',', rows) + "]"))
            .Json(HttpStatusCode.Accepted);
        return (t, device, other);
    }

    [Fact]
    public async Task Query_ReturnsBucketsPerSeries_FilteredByObjectAndTag()
    {
        var (t, device, _) = await SeedAsync();
        var tina = t.As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator);
        var result = await (await tina.PostJson(Query(device),
            Body("""[{"field":"Temperature","fn":"avg"},{"field":"Temperature","fn":"max"},{"field":"Humidity","fn":"max"}]"""))).Json();
        Assert.Equal("1h", result.GetProperty("bucket").GetString());
        Assert.Equal(3, result.GetProperty("times").GetArrayLength());
        var s = Assert.Single(result.GetProperty("series").EnumerateArray());
        Assert.Equal("[21,null,30]", s.GetProperty("values").GetProperty("Avg(Temperature)").GetRawText());
        Assert.Equal("[22,null,30]", s.GetProperty("values").GetProperty("Max(Temperature)").GetRawText());
        Assert.Equal("[40,null,45]", s.GetProperty("values").GetProperty("Max(Humidity)").GetRawText());
        Assert.Equal("[2,0,1]", s.GetProperty("count").GetRawText()); // the largest count of any source per bucket
        Assert.DoesNotContain("99", result.GetRawText()); // the other device's reading
    }

    [Fact]
    public async Task Query_ValidatesTheRequest_AndHidesUnreadableObjectsAndSeries()
    {
        var (t, device, _) = await SeedAsync();
        var tina = t.As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator);
        const string temperature = """[{"field":"Temperature","fn":"avg"}]""";
        var unknown = await (await tina.PostJson(Query(device), Body("""[{"field":"Pressure","fn":"avg"}]"""))).Problem(HttpStatusCode.BadRequest);
        Assert.Contains("Unknown series 'Pressure'", unknown);
        await (await tina.PostJson(Query(device), Body(temperature, ""","splitBy":"Metric" """))).Problem(HttpStatusCode.BadRequest);
        await (await tina.PostJson(Query(device), Body(temperature, ""","filter":{"field":"Value","op":"gt","value":1}"""))).Problem(HttpStatusCode.BadRequest);
        await (await tina.PostJson(Query(device), """{"series":[{"field":"Temperature","fn":"avg"}]}""")).Problem(HttpStatusCode.BadRequest);
        // Missing object and foreign tenant: the same 404.
        await (await tina.PostJson(Query(Guid.CreateVersion7()), Body(temperature))).Problem(HttpStatusCode.NotFound);
        await (await new Tenant(api).As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator).PostJson(Query(device), Body(temperature)))
            .Problem(HttpStatusCode.NotFound);
        // Viewer: the device is readable but the readings are not (Deny SensorReading Read) ⇒ the series do not exist for it.
        var viewer = await (await t.As(Guid.CreateVersion7(), SampleRoles.Viewer).PostJson(Query(device), Body(temperature))).Problem(HttpStatusCode.BadRequest);
        Assert.Equal(unknown.Replace("Pressure", "Temperature", StringComparison.Ordinal), viewer);
    }

    [Fact]
    public async Task Latest_ReturnsTheNewestReadingPerObject_ForReadableIdsOnly()
    {
        var (t, device, other) = await SeedAsync();
        var tina = t.As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator);
        var missing = Guid.CreateVersion7();
        // The readings are from T0 (fixed, in the past): a 30-day window around them only exists for tests running near that date, so
        // the check uses the response shape and the absence of unreadable ids; values may be null when T0 is older than 30 days.
        var result = await (await tina.PostJson("/api/series/latest",
            $$"""{"entity":"{{Device.EntityId}}","ids":["{{device}}","{{missing}}","{{other}}"],"within":"30d"}""")).Json();
        var items = result.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal([device, other], items.Select(i => i.GetProperty("id").GetGuid()));
        Assert.Equal(["Temperature", "Humidity"], items[0].GetProperty("values").EnumerateObject().Select(p => p.Name));

        var now = DateTimeOffset.UtcNow;
        await (await tina.PostJson(Ingest, $$"""[{"deviceId":"{{device}}","metric":"temperature","value":23.5,"quality":1,"timestamp":"{{now.AddMinutes(-3):O}}"},{"deviceId":"{{device}}","metric":"temperature","value":24.5,"quality":1,"timestamp":"{{now.AddMinutes(-1):O}}"}]"""))
            .Json(HttpStatusCode.Accepted);
        var latest = await (await tina.PostJson("/api/series/latest",
            $$"""{"entity":"{{Device.EntityId}}","ids":["{{device}}"],"series":["Temperature"],"within":"1h"}""")).Json();
        var value = Assert.Single(latest.GetProperty("items").EnumerateArray()).GetProperty("values").GetProperty("Temperature");
        Assert.Equal(24.5, value.GetProperty("value").GetDouble());

        await (await tina.PostJson("/api/series/latest", $$"""{"entity":"{{Device.EntityId}}","ids":[],"within":"2h"}""")).Problem(HttpStatusCode.BadRequest);
        await (await tina.PostJson("/api/series/latest", $$"""{"entity":"{{Device.EntityId}}","ids":[],"series":["Nope"]}""")).Problem(HttpStatusCode.BadRequest);
        var tooMany = string.Join(',', Enumerable.Range(0, 201).Select(_ => $"\"{Guid.CreateVersion7()}\""));
        await (await tina.PostJson("/api/series/latest", $$"""{"entity":"{{Device.EntityId}}","ids":[{{tooMany}}]}""")).Problem(HttpStatusCode.BadRequest);
        await (await tina.PostJson("/api/series/latest", """{"entity":"Inventory.Product","ids":[]}""")).Problem(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Meta_ListsReadableSeries_AndTheSeriesTab()
    {
        var meta = await (await api.Client(Guid.CreateVersion7(), Guid.CreateVersion7(), SampleRoles.TelemetryOperator).GetAsync("/api/meta")).Json();
        var device = meta.GetProperty("entities").EnumerateArray().Single(e => e.GetProperty("id").GetString() == Device.EntityId);
        var series = device.GetProperty("series").EnumerateArray().ToList();
        Assert.Equal(["Temperature", "Humidity"], series.Select(s => s.GetProperty("name").GetString()));
        Assert.Equal(("°C", "linear", "avg", SensorReading.EntityId), (series[0].GetProperty("unit").GetString(),
            series[0].GetProperty("interpolation").GetString(), series[0].GetProperty("aggregate").GetString(), series[0].GetProperty("source").GetString()));
        Assert.Equal(("step", "max"), (series[1].GetProperty("interpolation").GetString(), series[1].GetProperty("aggregate").GetString()));
        Assert.Equal("http://qudt.org/vocab/quantitykind/Temperature", series[0].GetProperty("semantic").GetProperty("id").GetString());
        Assert.Contains("panel:series", device.GetProperty("detailView").GetRawText());

        var viewer = await (await api.Client(Guid.CreateVersion7(), Guid.CreateVersion7(), SampleRoles.Viewer).GetAsync("/api/meta")).Json();
        var hidden = viewer.GetProperty("entities").EnumerateArray().Single(e => e.GetProperty("id").GetString() == Device.EntityId);
        Assert.False(hidden.TryGetProperty("series", out _));
        Assert.DoesNotContain("panel:series", hidden.GetProperty("detailView").GetRawText());
    }

    [Fact]
    public async Task Mcp_TimeSeriesTool_ReadsTheObjectSeries()
    {
        var (t, device, _) = await SeedAsync();
        await using var host = McpClient.Host(api);
        var mcp = McpClient.For(api, host, Guid.CreateVersion7(), t.Id, SampleRoles.TelemetryOperator);
        var tools = await mcp.Tools();
        Assert.Contains("keel_timeseries", McpClient.Names(tools));
        Assert.Equal([Device.EntityId], McpClient.Enum(tools, "keel_timeseries", "entity"));
        var data = await mcp.Data("keel_timeseries", $$"""
            {"entity":"{{Device.EntityId}}","id":"{{device}}","series":["Temperature"],"from":"{{T0:O}}","to":"{{T0.AddHours(3):O}}","bucket":"1h"}
            """);
        Assert.Equal("[21,null,30]", Assert.Single(data.GetProperty("series").EnumerateArray()).GetProperty("values").GetProperty("Avg(Temperature)").GetRawText());
        var describe = await mcp.Data("keel_describe", $$"""{"entity":"{{Device.EntityId}}"}""");
        Assert.Equal(["Temperature", "Humidity"], describe.GetProperty("series").EnumerateArray().Select(s => s.GetProperty("name").GetString()));
        var error = await mcp.Error("keel_timeseries", $$"""
            {"entity":"{{Device.EntityId}}","id":"{{device}}","series":["Nope"],"from":"{{T0:O}}","to":"{{T0.AddHours(3):O}}"}
            """);
        Assert.Contains("Unknown series", error.GetRawText());

        var viewer = McpClient.For(api, host, Guid.CreateVersion7(), t.Id, SampleRoles.Viewer);
        Assert.DoesNotContain("keel_timeseries", McpClient.Names(await viewer.Tools()));
    }
}
