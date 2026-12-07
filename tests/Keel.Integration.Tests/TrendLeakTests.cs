using Keel.AspNetCore.Live;
using Keel.TestSupport;
using Microsoft.Extensions.DependencyInjection;

namespace Keel.Integration.Tests;

/// <summary>
/// Trend series (<c>POST /api/telemetry/{entity}/series</c>) against the real host and ClickHouse with tenant row policies: a denied member
/// is indistinguishable from an unknown one, an object-denied device is absent from values, counts and split keys (and cannot push a
/// visible key into "others"), other tenants' readings never appear, and telemetry ingest publishes no live events (no values on the wire).
/// </summary>
public sealed class TrendLeakTests(KeelStack stack)
{
    private const string Ingest = $"/api/telemetry/{SensorReading.EntityId}";
    private const string Series = Ingest + "/series";

    private static string Body(DateTimeOffset from, DateTimeOffset to, string extra) =>
        $$"""{"from":"{{from.UtcDateTime:O}}","to":"{{to.UtcDateTime:O}}"{{extra}}}""";

    private static string Reading(Guid device, string metric, double value, DateTimeOffset at) =>
        $$"""{"deviceId":"{{device}}","metric":"{{metric}}","value":{{value.ToString(System.Globalization.CultureInfo.InvariantCulture)}},"quality":7,"timestamp":"{{at.UtcDateTime:O}}"}""";

    /// <summary>A fresh tenant with readings of a visible device (1 per minute, value 1) and the hidden device (3 per minute, value 1000).</summary>
    private async Task<(Tenant Tenant, Guid Visible, DateTimeOffset T0)> SeedAsync()
    {
        var t = new Tenant(stack);
        var visible = Guid.CreateVersion7();
        var t0 = new DateTimeOffset(DateTimeOffset.UtcNow.UtcDateTime.Date, TimeSpan.Zero).AddDays(-2).AddHours(6);
        var rows = new List<string>();
        for (var i = 0; i < 10; i++)
        {
            rows.Add(Reading(visible, "temperature", 1, t0.AddMinutes(i)));
            for (var k = 0; k < 3; k++) rows.Add(Reading(TestRoles.HiddenDevice, "secret-metric", 1000, t0.AddMinutes(i).AddSeconds(k)));
        }
        var ingest = t.As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator);
        Assert.Equal(40, (await (await ingest.PostJson(Ingest, "[" + string.Join(',', rows) + "]")).Json(HttpStatusCode.Accepted)).GetProperty("rows").GetInt32());
        return (t, visible, t0);
    }

    [Fact]
    public async Task DeniedMember_IsTheSame400_AsAnUnknownOne()
    {
        var watcher = new Tenant(stack).As(Guid.CreateVersion7(), TestRoles.TrendWatcher);
        var now = DateTimeOffset.UtcNow;
        string Field(string f) => Body(now.AddHours(-1), now, $$""","series":[{"field":"{{f}}","fn":"avg"}]""");
        var denied = await (await watcher.PostJson(Series, Field("Quality"))).Problem(HttpStatusCode.BadRequest);
        var unknown = await (await watcher.PostJson(Series, Field("Qualitz"))).Problem(HttpStatusCode.BadRequest);
        Assert.Equal(unknown.Replace("Qualitz", "Quality", StringComparison.Ordinal), denied);
        // Neither as a split member nor in the filter.
        var split = Body(now.AddHours(-1), now, ""","series":[{"field":"Value","fn":"avg"}],"splitBy":"Quality" """);
        await (await watcher.PostJson(Series, split)).Problem(HttpStatusCode.BadRequest);
        var filter = Body(now.AddHours(-1), now, ""","series":[{"field":"Value","fn":"avg"}],"filter":{"field":"Quality","op":"gt","value":0}""");
        await (await watcher.PostJson(Series, filter)).Problem(HttpStatusCode.BadRequest);
        // The meta chart of a role with the member is unaffected; the denied role sees no Quality member at all.
        var meta = await (await watcher.GetAsync("/api/meta")).Json();
        var reading = meta.GetProperty("entities").EnumerateArray().Single(e => e.GetProperty("id").GetString() == SensorReading.EntityId);
        Assert.DoesNotContain(reading.GetProperty("members").EnumerateArray(), m => m.GetProperty("name").GetString() == "Quality");
    }

    [Fact]
    public async Task ObjectDeniedDevice_IsAbsentFromValuesCountsAndSplitKeys()
    {
        var (t, visible, t0) = await SeedAsync();
        var watcher = t.As(Guid.CreateVersion7(), TestRoles.TrendWatcher);
        var operatorClient = t.As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator);
        const string values = ""","bucket":"1h","series":[{"field":"Value","fn":"avg"},{"field":"Value","fn":"max"},{"field":"Value","fn":"count"}]""";

        var byDevice = await (await watcher.PostJson(Series, Body(t0, t0.AddHours(1), values + ""","splitBy":"DeviceId","top":1"""))).Json();
        var s = Assert.Single(byDevice.GetProperty("series").EnumerateArray());
        Assert.Equal(visible, s.GetProperty("key").GetGuid());
        Assert.False(byDevice.GetProperty("truncated").GetBoolean());
        Assert.Equal("[10]", s.GetProperty("count").GetRawText());
        Assert.Equal("[1]", s.GetProperty("values").GetProperty("Max(Value)").GetRawText());

        var byMetric = await (await watcher.PostJson(Series, Body(t0, t0.AddHours(1), values + ""","splitBy":"Metric" """))).Json();
        Assert.Equal(["temperature"], byMetric.GetProperty("series").EnumerateArray().Select(x => x.GetProperty("key").GetString()));
        var raw = byDevice.GetRawText() + byMetric.GetRawText();
        Assert.DoesNotContain(TestRoles.HiddenDevice.ToString(), raw);
        Assert.DoesNotContain("secret-metric", raw);
        Assert.DoesNotContain("1000", raw);

        // Naming the hidden device in the filter finds nothing (gaps only), the unsplit total ignores it.
        var named = $$$""","filter":{"field":"DeviceId","op":"eq","value":"{{{TestRoles.HiddenDevice}}}"}""";
        var none = await (await watcher.PostJson(Series, Body(t0, t0.AddHours(1), values + named))).Json();
        Assert.Equal("[0]", Assert.Single(none.GetProperty("series").EnumerateArray()).GetProperty("count").GetRawText());
        var total = await (await watcher.PostJson(Series, Body(t0, t0.AddHours(1), values))).Json();
        Assert.Equal("[10]", Assert.Single(total.GetProperty("series").EnumerateArray()).GetProperty("values").GetProperty("Count(Value)").GetRawText());

        // Control: a role without the deny sees both devices.
        var all = await (await operatorClient.PostJson(Series, Body(t0, t0.AddHours(1), values + ""","splitBy":"DeviceId" """))).Json();
        Assert.Equal(2, all.GetProperty("series").GetArrayLength());
    }

    [Fact]
    public async Task OtherTenantsReadings_NeverAppear()
    {
        var (a, visible, t0) = await SeedAsync();
        var b = new Tenant(stack).As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator);
        var body = Body(t0, t0.AddHours(1), ""","bucket":"1h","series":[{"field":"Value","fn":"count"}],"splitBy":"DeviceId" """);
        Assert.Equal(0, (await (await b.PostJson(Series, body)).Json()).GetProperty("series").GetArrayLength());
        var named = Body(t0, t0.AddHours(1), $$$""","bucket":"1h","series":[{"field":"Value","fn":"count"}],"filter":{"field":"DeviceId","op":"eq","value":"{{{visible}}}"}""");
        Assert.Equal("[0]", Assert.Single((await (await b.PostJson(Series, named)).Json()).GetProperty("series").EnumerateArray()).GetProperty("count").GetRawText());
        var own = await (await a.As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator).PostJson(Series, named)).Json();
        Assert.Equal("[10]", Assert.Single(own.GetProperty("series").EnumerateArray()).GetProperty("count").GetRawText());
        // Roles without telemetry read are refused outright.
        await (await stack.Victor.PostJson(Series, body)).Problem(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Ingest_PublishesNoLiveEvents()
    {
        var t = new Tenant(stack);
        var tina = t.As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator);
        await stack.Factory.Services.GetRequiredService<LiveListener>().Listening.WaitAsync(TimeSpan.FromSeconds(30));
        await using var stream = await SseStream.OpenAsync(t.Manager);
        Assert.Equal("hello", (await stream.NextAsync())?.Event);
        var device = Guid.CreateVersion7();
        await (await tina.PostJson(Ingest, "[" + Reading(device, "pressure", 4242.5, DateTimeOffset.UtcNow) + "]")).Json(HttpStatusCode.Accepted);
        // Witness: a regular commit of the same tenant arrives; nothing about the readings came before or with it.
        var category = await t.CategoryAsync("Witness");
        var change = await stream.NextAsync("change", TimeSpan.FromSeconds(15));
        Assert.True(change is not null, "No change event arrived:\n" + stream.Raw);
        Assert.Contains(category.ToString(), change.Data);
        Assert.DoesNotContain(SensorReading.EntityId, stream.Raw);
        Assert.DoesNotContain("4242", stream.Raw);
        Assert.DoesNotContain(device.ToString(), stream.Raw);
    }
}
