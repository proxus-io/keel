using Keel.AspNetCore;
using Keel.AspNetCore.Alarms;
using Microsoft.Extensions.DependencyInjection;

namespace Keel.Integration.Tests;

/// <summary>
/// <c>POST /api/dashboards/query</c> against the real host, PostgreSQL RLS and ClickHouse: every widget query runs as the viewer through
/// the regular query APIs — rows / groups / totals with compare, telemetry series, latest values, object series and alarms; a type-level
/// denial or unknown entity is a bare <c>forbidden</c>, row-level rules filter rows, object variables keep only readable ids, and one bad
/// query never fails the batch.
/// </summary>
public sealed class DashboardQueryLeakTests(KeelStack stack)
{
    private const string Url = "/api/dashboards/query";

    private static string Batch(string queries, string time = """{"from":"now-1h","zone":"utc"}""", string extra = "") =>
        $$"""{"time":{{time}}{{extra}},"queries":[{{queries}}]}""";

    private static string Item(string widget, string query, string extra = "") => $$"""{"widget":"{{widget}}"{{extra}},"query":{{query}}}""";

    private static async Task<Dictionary<string, JsonElement>> RunAsync(HttpClient client, string body)
    {
        var response = await (await client.PostJson(Url, body)).Json();
        Assert.Equal(JsonValueKind.String, response.GetProperty("time").GetProperty("from").ValueKind);
        return response.GetProperty("results").EnumerateArray()
            .ToDictionary(r => r.GetProperty("widget").GetString() + "." + r.GetProperty("ref").GetString());
    }

    private static JsonElement Field(JsonElement result, string name) =>
        result.GetProperty("frame").GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("name").GetString() == name);

    private static List<string?> Strings(JsonElement field) => [.. field.GetProperty("values").EnumerateArray().Select(v => v.ValueKind == JsonValueKind.Null ? null : v.ToString())];

    private static string Status(JsonElement result) => result.GetProperty("status").GetString()!;

    [Fact]
    public async Task EntityQueries_RunAsTheViewer_RowsGroupsTotalsCompare_ForbiddenAndErrorsIsolated()
    {
        var t = new Tenant(stack);
        var rep = Guid.CreateVersion7();
        await t.ProductAsync("Own-A", rep, price: 10m, stock: 3);
        await t.ProductAsync("Own-B", rep, price: 5m, stock: 7);
        await t.ProductAsync("Foreign", Guid.CreateVersion7(), price: 100m, stock: 1);
        var product = Product.EntityId;
        var body = Batch(string.Join(',',
            Item("rows", $$"""{"ref":"A","source":"entity","entity":"{{product}}","select":["Name","Price"],"sort":[{"field":"Name"}]}"""),
            Item("rows2", $$"""{"ref":"A","source":"entity","entity":"{{product}}","select":["Name","Price"],"sort":[{"field":"Name"}]}"""), // deduplicated
            Item("groups", $$"""{"ref":"A","source":"entity","entity":"{{product}}","groupBy":"Status","aggregates":[{"fn":"count"},{"field":"Price","fn":"sum"}]}"""),
            Item("stat", $$"""{"ref":"A","source":"entity","entity":"{{product}}","timeField":"UpdatedAt","aggregates":[{"field":"Stock","fn":"sum"}],"compare":true}"""),
            Item("bad", $$"""{"ref":"A","source":"entity","entity":"{{product}}","select":["Nope"]}"""),
            Item("unknown", """{"ref":"A","source":"entity","entity":"No.Such"}"""),
            Item("malformed", """{"ref":"A","source":"entity"}""")));

        var manager = await RunAsync(t.Manager, body);
        Assert.Equal(["Foreign", "Own-A", "Own-B"], Strings(Field(manager["rows.A"], "Name")));
        Assert.Equal(manager["rows.A"].GetProperty("frame").GetRawText(), manager["rows2.A"].GetProperty("frame").GetRawText());
        Assert.Equal("number", Field(manager["rows.A"], "Price").GetProperty("type").GetString());
        Assert.Equal(product, Field(manager["rows.A"], "Price").GetProperty("entity").GetString());
        Assert.Equal(["3"], Strings(Field(manager["groups.A"], "count")));
        Assert.Equal(["115"], Strings(Field(manager["groups.A"], "Sum(Price)")));
        Assert.Equal(["11"], Strings(Field(manager["stat.A"], "Sum(Stock)")));
        var previous = manager["stat.A"].GetProperty("frame").GetProperty("previous");
        Assert.Equal(0, previous.GetProperty("count").GetDouble()); // nothing was updated in the hour before
        // The same message as the regular API, the batch still answers the others.
        var direct = await (await t.Manager.PostJson(Http.QueryUrl(product), """{"select":["Nope"]}""")).Problem(HttpStatusCode.BadRequest);
        Assert.Equal("error", Status(manager["bad.A"]));
        Assert.Equal(direct, manager["bad.A"].GetProperty("message").GetString());
        Assert.Equal("error", Status(manager["malformed.A"]));
        Assert.Equal("""{"widget":"unknown","ref":"A","status":"forbidden"}""", manager["unknown.A"].GetRawText());

        // Row-level rule (own products only): the same widgets show only the rep's rows and totals.
        var own = await RunAsync(t.As(rep, TestRoles.OwnProducts), body);
        Assert.Equal(["Own-A", "Own-B"], Strings(Field(own["rows.A"], "Name")));
        Assert.Equal(["2"], Strings(Field(own["groups.A"], "count")));
        Assert.Equal(["15"], Strings(Field(own["groups.A"], "Sum(Price)")));
        Assert.DoesNotContain("Foreign", (await (await t.As(rep, TestRoles.OwnProducts).PostJson(Url, body)).Content.ReadAsStringAsync()),
            StringComparison.Ordinal);

        // No Product access: every product widget is a bare forbidden, exactly like an unknown entity.
        var blind = await RunAsync(t.As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator), body);
        foreach (var widget in new[] { "rows", "groups", "stat", "bad", "unknown" })
            Assert.Equal($$"""{"widget":"{{widget}}","ref":"A","status":"forbidden"}""", blind[widget + ".A"].GetRawText());

        // Envelope errors are 400 for the whole request.
        await (await t.Manager.PostJson(Url, """{"time":{"from":"tomorrowish"},"queries":[]}""")).Problem(HttpStatusCode.BadRequest);
        await (await t.Manager.PostJson(Url, """{"time":{"from":"now"},"queries":[],"x":1}""")).Problem(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task ObjectVariables_KeepOnlyReadableIds_AndSubstituteValues()
    {
        var t = new Tenant(stack);
        var open = await t.CategoryAsync("Tools", TestRoles.PublicCategoryCode);
        var secret = await t.CategoryAsync("Secret", TestRoles.SecretCode);
        await t.ProductAsync("In-open", Guid.CreateVersion7(), category: open);
        await t.ProductAsync("In-secret", Guid.CreateVersion7(), category: secret);
        await t.ProductAsync("No-category", Guid.CreateVersion7());
        var query = $$$"""{"ref":"A","source":"entity","entity":"{{{Product.EntityId}}}","select":["Name"],"sort":[{"field":"Name"}],"filter":{"field":"CategoryId","op":"in","param":"cat"}}""";
        string Body(string values) => Batch(Item("w", query), extra: $$""","variables":{"cat":{{values}}}""");

        var catalog = t.As(Guid.CreateVersion7(), TestRoles.PublicCatalog);
        // The secret category is not readable: its id is dropped silently (no oracle), only the open one filters.
        var both = await RunAsync(catalog, Body($"""["{open}","{secret}"]"""));
        Assert.Equal(["In-open"], Strings(Field(both["w.A"], "Name")));
        // Only the unreadable id: no value left ⇒ the condition matches nothing (not "no condition").
        var onlySecret = await RunAsync(catalog, Body($"""["{secret}"]"""));
        Assert.Equal("ok", Status(onlySecret["w.A"]));
        Assert.Empty(Strings(Field(onlySecret["w.A"], "Name")));
        // A literal filter in /api/data would show the product: the drop is the dashboard's, not RLS.
        Assert.Single(await catalog.AllRows(Product.EntityId, $$$"""{"filter":{"field":"CategoryId","op":"eq","value":"{{{secret}}}"}}"""));
        // The all-marker removes the condition; the manager sees both categories.
        Assert.Equal(3, Strings(Field((await RunAsync(catalog, Body("""["$__all"]""")))["w.A"], "Name")).Count);
        Assert.Equal(["In-open", "In-secret"], Strings(Field((await RunAsync(t.Manager, Body($"""["{open}","{secret}"]""")))["w.A"], "Name")));
    }

    [Fact]
    public async Task TelemetrySeriesLatestObjectSeriesAndAlarms()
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
        var now = DateTimeOffset.UtcNow;
        var t0 = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 0, TimeSpan.Zero).AddHours(-2);
        string Reading(Guid d, string metric, double value, int minutes) =>
            $$"""{"deviceId":"{{d}}","metric":"{{metric}}","value":{{Http.Inv((decimal)value)}},"quality":1,"timestamp":"{{t0.AddMinutes(minutes).UtcDateTime:O}}"}""";
        var rows = new[]
        {
            Reading(visible, "temperature", 20, 5), Reading(visible, "temperature", 30, 65), Reading(visible, "humidity", 50, 10),
            Reading(hidden, "temperature", 99, 5),
        };
        await (await t.As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator).PostJson($"/api/telemetry/{SensorReading.EntityId}",
            "[" + string.Join(',', rows) + "]")).Json(HttpStatusCode.Accepted);

        var time = $$"""{"from":"{{t0.UtcDateTime:O}}","to":"{{t0.AddHours(2).UtcDateTime:O}}","zone":"utc"}""";
        var body = Batch(string.Join(',',
            Item("trend", $$$"""{"ref":"A","source":"telemetry","entity":"{{{SensorReading.EntityId}}}","series":[{"field":"Value","fn":"max"}],"splitBy":"Metric","bucket":"1h","filter":{"field":"DeviceId","op":"eq","param":"this"}}"""),
            Item("latest", $$"""{"ref":"A","source":"latest","entity":"{{Device.EntityId}}","ids":{"param":"devices"},"series":["Temperature"]}"""),
            Item("object", $$"""{"ref":"A","source":"objectSeries","entity":"{{Device.EntityId}}","id":{"param":"this"},"series":[{"field":"Temperature","fn":"avg"}],"bucket":"1h"}""", ""","width":600""")),
            time, $$""","variables":{"devices":["{{visible}}","{{hidden}}"]},"context":{"entity":"{{Device.EntityId}}","id":"{{visible}}"}""");

        var tina = await RunAsync(t.As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator), body);
        var trend = tina["trend.A"];
        Assert.Equal("ok", Status(trend));
        var fields = trend.GetProperty("frame").GetProperty("fields").EnumerateArray().ToList();
        Assert.Equal("time", fields[0].GetProperty("name").GetString());
        Assert.Equal(2, fields[0].GetProperty("values").GetArrayLength());
        var temperature = fields.Single(f => f.TryGetProperty("series", out var s) && s.GetString() == "temperature");
        Assert.Equal("[20,30]", temperature.GetProperty("values").GetRawText());
        Assert.DoesNotContain("99", trend.GetRawText(), StringComparison.Ordinal); // `this` = the visible device only
        var latest = tina["latest.A"];
        Assert.Equal([visible.ToString(), hidden.ToString()], Strings(Field(latest, "id"))); // both readable for the operator
        Assert.Equal(["30", "99"], Strings(Field(latest, "Temperature")));
        var objectSeries = tina["object.A"];
        Assert.Equal("[20,30]", Field(objectSeries, "Avg(Temperature)").GetProperty("values").GetRawText());

        // The watcher cannot read the hidden device: the variable keeps only the visible one, `this` on the hidden device is empty.
        var watcher = t.As(Guid.CreateVersion7(), TestRoles.SeriesWatcher);
        var watched = await RunAsync(watcher, body.Replace(visible.ToString() + "\"}", hidden + "\"}", StringComparison.Ordinal));
        Assert.Equal([visible.ToString()], Strings(Field(watched["latest.A"], "id")));
        Assert.Single(watched["object.A"].GetProperty("frame").GetProperty("fields").EnumerateArray()); // the time field only
        Assert.Single(watched["trend.A"].GetProperty("frame").GetProperty("fields").EnumerateArray()); // no series: `this` matches nothing
        Assert.DoesNotContain("99", watched["trend.A"].GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Alarms_FollowAlarmVisibility()
    {
        var t = new Tenant(stack);
        var low = await t.ProductAsync("Low", Guid.CreateVersion7(), stock: 1);
        var other = await t.ProductAsync("Other-low", Guid.CreateVersion7(), stock: 2);
        var runtime = stack.Factory.Services.GetRequiredService<KeelRuntime>();
        var rule = runtime.AlarmRules[Product.EntityId + ".LowStock"];
        for (var attempt = 0; attempt < 50 && (await runtime.AlarmEngine.EvaluateEntityAsync(t.Id, rule, null, CancellationToken.None)).Locked; attempt++)
            await Task.Delay(100);
        var body = Batch(string.Join(',',
            Item("all", """{"ref":"A","source":"alarms","minSeverity":"critical"}"""),
            Item("one", $$$"""{"ref":"A","source":"alarms","entity":"{{{Product.EntityId}}}","ids":{"param":"p"}}""")),
            extra: $$""","variables":{"p":["{{low}}"]}""");
        var manager = await RunAsync(t.Manager, body);
        Assert.Equal(2, Field(manager["all.A"], "id").GetProperty("values").GetArrayLength());
        Assert.Equal([low.ToString()], Strings(Field(manager["one.A"], "scopeId")));
        Assert.Equal(["critical"], Strings(Field(manager["one.A"], "severity")));
        // A rule hidden by DenyAlarm: empty frames, never a hint.
        var muted = await RunAsync(t.As(Guid.CreateVersion7(), TestRoles.NoLowStockAlarm), body);
        Assert.Equal(0, Field(muted["all.A"], "id").GetProperty("values").GetArrayLength());
        Assert.DoesNotContain(other.ToString(), muted["all.A"].GetRawText(), StringComparison.Ordinal);
    }
}
