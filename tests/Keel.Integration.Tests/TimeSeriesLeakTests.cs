namespace Keel.Integration.Tests;

/// <summary>
/// Time-series properties (<c>[TimeSeries]</c> on Device) against the real host, PostgreSQL RLS and ClickHouse row policies: an unreadable
/// object is a 404 (single) or absent (batch), a series denied like a member is the same 400 as an unknown one and absent from
/// <c>/api/meta</c>, hidden readings (telemetry object rule) shape no bucket and no latest value, other tenants' objects and readings never
/// appear.
/// </summary>
public sealed class TimeSeriesLeakTests(KeelStack stack)
{
    private const string Ingest = $"/api/telemetry/{SensorReading.EntityId}";
    private static string Query(Guid device) => $"/api/data/{Device.EntityId}/{device}/series/query";

    private static string Reading(Guid device, string metric, double value, int quality, DateTimeOffset at) =>
        $$"""{"deviceId":"{{device}}","metric":"{{metric}}","value":{{Http.Inv((decimal)value)}},"quality":{{quality}},"timestamp":"{{at.UtcDateTime:O}}"}""";

    private static string Body(DateTimeOffset t0, string series) =>
        $$"""{"from":"{{t0.UtcDateTime:O}}","to":"{{t0.AddHours(1).UtcDateTime:O}}","bucket":"1h","series":{{series}}}""";

    /// <summary>A tenant with a visible and a hidden device; readings 1 (quality 1) and 5000 (quality 13, hidden) of each metric.</summary>
    private async Task<(Tenant Tenant, Guid Visible, Guid Hidden, DateTimeOffset T0)> SeedAsync()
    {
        var t = new Tenant(stack);
        var admin = t.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        var warehouse = (await (await admin.PostJson(Http.DataUrl(Warehouse.EntityId), """{"name":"W","code":"W"}""")).Json(HttpStatusCode.Created))
            .GetProperty("Id").GetGuid();
        async Task<Guid> DeviceAsync(string name) =>
            (await (await admin.PostJson(Http.DataUrl(Device.EntityId), $$"""{"name":"{{name}}","serialNumber":"S","warehouseId":"{{warehouse}}"}"""))
                .Json(HttpStatusCode.Created)).GetProperty("Id").GetGuid();
        var visible = await DeviceAsync("Visible device");
        var hidden = await DeviceAsync(TestRoles.HiddenDeviceName);
        var t0 = DateTimeOffset.UtcNow.AddHours(-2);
        t0 = new DateTimeOffset(t0.Year, t0.Month, t0.Day, t0.Hour, 0, 0, TimeSpan.Zero);
        var rows = new List<string>();
        foreach (var d in new[] { visible, hidden })
            foreach (var metric in new[] { "temperature", "humidity" })
            {
                rows.Add(Reading(d, metric, 1, 1, t0.AddMinutes(5)));
                rows.Add(Reading(d, metric, 5000, 13, t0.AddMinutes(30))); // newest, but hidden from the watcher
            }
        await (await t.As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator).PostJson(Ingest, "[" + string.Join(',', rows) + "]"))
            .Json(HttpStatusCode.Accepted);
        return (t, visible, hidden, t0);
    }

    [Fact]
    public async Task HiddenObjectsSeriesAndReadings_NeverShapeTheAnswer()
    {
        var (t, visible, hidden, t0) = await SeedAsync();
        var watcher = t.As(Guid.CreateVersion7(), TestRoles.SeriesWatcher);
        const string temperature = """[{"field":"Temperature","fn":"max"},{"field":"Temperature","fn":"count"}]""";

        var result = await (await watcher.PostJson(Query(visible), Body(t0, temperature))).Json();
        var values = Assert.Single(result.GetProperty("series").EnumerateArray()).GetProperty("values");
        Assert.Equal("[1]", values.GetProperty("Max(Temperature)").GetRawText());
        Assert.Equal("[1]", values.GetProperty("Count(Temperature)").GetRawText());
        Assert.DoesNotContain("5000", result.GetRawText());

        // The hidden device: the same 404 as a missing object.
        var hiddenProblem = await (await watcher.PostJson(Query(hidden), Body(t0, temperature))).Problem(HttpStatusCode.NotFound);
        var missingProblem = await (await watcher.PostJson(Query(Guid.CreateVersion7()), Body(t0, temperature))).Problem(HttpStatusCode.NotFound);
        Assert.Equal(missingProblem, hiddenProblem);

        // The denied series: the same 400 as an unknown one.
        var denied = await (await watcher.PostJson(Query(visible), Body(t0, """[{"field":"Humidity","fn":"max"}]"""))).Problem(HttpStatusCode.BadRequest);
        var unknown = await (await watcher.PostJson(Query(visible), Body(t0, """[{"field":"Humidiyt","fn":"max"}]"""))).Problem(HttpStatusCode.BadRequest);
        Assert.Equal(unknown.Replace("Humidiyt", "Humidity", StringComparison.Ordinal), denied);

        // Latest: the hidden device is absent, the hidden newest reading (5000) is not the latest value, Humidity cannot be asked for.
        var latest = await (await watcher.PostJson("/api/series/latest",
            $$"""{"entity":"{{Device.EntityId}}","ids":["{{visible}}","{{hidden}}"],"within":"24h"}""")).Json();
        var item = Assert.Single(latest.GetProperty("items").EnumerateArray());
        Assert.Equal(visible, item.GetProperty("id").GetGuid());
        Assert.Equal(["Temperature"], item.GetProperty("values").EnumerateObject().Select(p => p.Name));
        Assert.Equal(1, item.GetProperty("values").GetProperty("Temperature").GetProperty("value").GetDouble());
        Assert.DoesNotContain(hidden.ToString(), latest.GetRawText());
        await (await watcher.PostJson("/api/series/latest", $$"""{"entity":"{{Device.EntityId}}","ids":["{{visible}}"],"series":["Humidity"]}"""))
            .Problem(HttpStatusCode.BadRequest);

        // Meta: only the readable series.
        var meta = await (await watcher.GetAsync("/api/meta")).Json();
        var device = meta.GetProperty("entities").EnumerateArray().Single(e => e.GetProperty("id").GetString() == Device.EntityId);
        Assert.Equal(["Temperature"], device.GetProperty("series").EnumerateArray().Select(s => s.GetProperty("name").GetString()));

        // Control: a role without the denies sees both devices, both series and the newest (5000) reading.
        var operatorClient = t.As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator);
        var all = await (await operatorClient.PostJson("/api/series/latest",
            $$"""{"entity":"{{Device.EntityId}}","ids":["{{visible}}","{{hidden}}"],"within":"24h"}""")).Json();
        Assert.Equal(2, all.GetProperty("items").GetArrayLength());
        Assert.Contains("5000", all.GetRawText());
    }

    [Fact]
    public async Task OtherTenants_ObjectsAndReadings_NeverAppear()
    {
        var (a, visible, _, t0) = await SeedAsync();
        var b = new Tenant(stack).As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator);
        await (await b.PostJson(Query(visible), Body(t0, """[{"field":"Temperature","fn":"avg"}]"""))).Problem(HttpStatusCode.NotFound);
        var latest = await (await b.PostJson("/api/series/latest", $$"""{"entity":"{{Device.EntityId}}","ids":["{{visible}}"]}""")).Json();
        Assert.Equal(0, latest.GetProperty("items").GetArrayLength());
        // Tenant B's own device with the same readings pattern sees only its own (none here).
        var own = await (await a.As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator).PostJson("/api/series/latest",
            $$"""{"entity":"{{Device.EntityId}}","ids":["{{visible}}"]}""")).Json();
        Assert.Single(own.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task ListColumns_AreTrimmedLikeTheSeries_AndTheBatchIsBoundedAndSecured()
    {
        var (t, visible, hidden, _) = await SeedAsync();
        var watcher = t.As(Guid.CreateVersion7(), TestRoles.SeriesWatcher);
        static string Latest(string entity, IEnumerable<Guid> ids) =>
            $$"""{"entity":"{{entity}}","ids":[{{string.Join(',', ids.Select(i => $"\"{i}\""))}}],"within":"24h"}""";

        // Meta: the default list offers the readable series as hidden columns; the denied Humidity is no column.
        var meta = await (await watcher.GetAsync("/api/meta")).Json();
        var list = meta.GetProperty("entities").EnumerateArray().Single(e => e.GetProperty("id").GetString() == Device.EntityId).GetProperty("listView");
        var columns = list.GetProperty("columns").EnumerateArray().Select(c => c.GetString()).ToList();
        Assert.Contains("Temperature", columns);
        Assert.DoesNotContain("Humidity", columns);
        Assert.Contains("Temperature", list.GetProperty("hiddenColumns").EnumerateArray().Select(c => c.GetString()));

        // A page of rows: duplicates answered once, the unreadable row absent, at most 200 ids, 201 is a 400.
        var page = new[] { visible, hidden, visible }.Concat(Enumerable.Range(0, 197).Select(_ => Guid.CreateVersion7())).ToList();
        var latest = await (await watcher.PostJson("/api/series/latest", Latest(Device.EntityId, page))).Json();
        Assert.Equal([visible], latest.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()));
        await (await watcher.PostJson("/api/series/latest", Latest(Device.EntityId, [.. page, Guid.CreateVersion7()]))).Problem(HttpStatusCode.BadRequest);

        // An entity the caller cannot read: the same 404 as an unknown one.
        var viewerOfNothing = t.As(Guid.CreateVersion7(), SampleRoles.Sales);
        var unreadable = await (await viewerOfNothing.PostJson("/api/series/latest", Latest(Device.EntityId, [visible]))).Problem(HttpStatusCode.NotFound);
        var unknown = await (await viewerOfNothing.PostJson("/api/series/latest", Latest("Telemetry.Nope", [visible]))).Problem(HttpStatusCode.NotFound);
        Assert.Equal(unknown, unreadable);
    }
}
