using Keel.AspNetCore;
using Keel.AspNetCore.Alarms;
using Keel.AspNetCore.Live;
using Keel.TestSupport;
using Microsoft.Extensions.DependencyInjection;

namespace Keel.Integration.Tests;

/// <summary>
/// Alarms against the real host: the business rule <c>Product.LowStock</c> (criteria) and the telemetry rule <c>SensorReading.HighValue</c>
/// (ClickHouse), evaluated directly through <see cref="AlarmEngine"/> (deterministic). Visibility follows the scope object (object
/// permissions), the watched member and <c>DenyAlarm</c>; invisible, unknown and foreign-tenant alarms are the same 404; commands need the
/// capability; message values the caller may not read are masked; alarm events carry no values and no ids for per-object readers.
/// </summary>
public sealed class AlarmLeakTests(KeelStack stack)
{
    private static readonly string LowStock = Product.EntityId + ".LowStock";
    private static readonly string HighValue = SensorReading.EntityId + ".HighValue";

    private KeelRuntime Runtime => stack.Factory.Services.GetRequiredService<KeelRuntime>();

    /// <summary>Evaluates a rule for the tenant (retries while the background evaluator holds the rule's lock).</summary>
    private async Task<AlarmPassResult> EvaluateAsync(Guid tenant, string ruleId, IReadOnlyCollection<Guid>? ids = null)
    {
        var rule = Runtime.AlarmRules[ruleId];
        for (var attempt = 0; ; attempt++)
        {
            var result = rule.IsTelemetry
                ? await Runtime.AlarmEngine.EvaluateTelemetryAsync(tenant, rule, CancellationToken.None)
                : await Runtime.AlarmEngine.EvaluateEntityAsync(tenant, rule, ids, CancellationToken.None);
            if (result.Locked || attempt > 50) return result;
            await Task.Delay(100);
        }
    }

    private static async Task<List<JsonElement>> ItemsAsync(HttpClient client, string query = "")
    {
        var page = await (await client.GetAsync("/api/alarms" + query)).Json();
        return [.. page.GetProperty("items").EnumerateArray()];
    }

    private static async Task<Guid> AlarmOfAsync(HttpClient client, Guid scope) =>
        (await ItemsAsync(client)).Single(a => a.GetProperty("scopeId").GetGuid() == scope).GetProperty("id").GetGuid();

    [Fact]
    public async Task ObjectPermissions_DecideVisibility_AndHiddenAlarmsAreThe404OfUnknownOnes()
    {
        var t = new Tenant(stack);
        var owner = Guid.CreateVersion7();
        var own = await t.ProductAsync("Own-low", owner, cost: 7.25m, stock: 2);
        var foreign = await t.ProductAsync("Foreign-low", Guid.CreateVersion7(), cost: 9.5m, stock: 1);
        await t.ProductAsync("Plenty", owner, stock: 50);
        Assert.Equal(2, (await EvaluateAsync(t.Id, LowStock, null)).Raised);

        var manager = await ItemsAsync(t.Manager);
        Assert.Equal(2, manager.Count);
        Assert.All(manager, a => Assert.True(a.GetProperty("canHandle").GetBoolean()));
        Assert.Contains(manager, a => a.GetProperty("message").GetString()!.Contains("7.25", StringComparison.Ordinal));
        var foreignAlarm = await AlarmOfAsync(t.Manager, foreign);

        // Own products only, Cost unreadable: one alarm, Cost masked, the other alarm is a plain 404.
        var rep = t.As(owner, TestRoles.OwnAlarmHandler);
        var mine = Assert.Single(await ItemsAsync(rep));
        Assert.Equal(own, mine.GetProperty("scopeId").GetGuid());
        Assert.Contains("•••", mine.GetProperty("message").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("7.25", mine.GetRawText(), StringComparison.Ordinal);
        var hidden = await (await rep.GetAsync($"/api/alarms/{foreignAlarm}")).Problem(HttpStatusCode.NotFound);
        Assert.Equal(await (await rep.GetAsync($"/api/alarms/{Guid.CreateVersion7()}")).Problem(HttpStatusCode.NotFound), hidden);
        await (await rep.PostJson($"/api/alarms/{foreignAlarm}/ack", "{}")).Problem(HttpStatusCode.NotFound);
        var summary = await (await rep.GetAsync("/api/alarms/summary")).Json();
        Assert.Equal(1, summary.GetProperty("open").GetInt32());
        Assert.DoesNotContain(foreign.ToString(), summary.GetRawText(), StringComparison.Ordinal);

        // A rule hidden by DenyAlarm: nothing, not even counts.
        var blind = t.As(Guid.CreateVersion7(), TestRoles.NoLowStockAlarm);
        Assert.Empty(await ItemsAsync(blind));
        Assert.Equal(0, (await (await blind.GetAsync("/api/alarms/summary")).Json()).GetProperty("open").GetInt32());
        await (await blind.GetAsync($"/api/alarms/{foreignAlarm}")).Problem(HttpStatusCode.NotFound);

        // Another tenant: the same 404, an empty list.
        var other = new Tenant(stack);
        await (await other.Manager.GetAsync($"/api/alarms/{foreignAlarm}")).Problem(HttpStatusCode.NotFound);
        await (await other.Manager.PostJson($"/api/alarms/{foreignAlarm}/comment", """{"comment":"x"}""")).Problem(HttpStatusCode.NotFound);
        Assert.Empty(await ItemsAsync(other.Manager));
    }

    [Fact]
    public async Task Commands_NeedTheCapability_FollowTheLifecycle_AndAreAudited()
    {
        var t = new Tenant(stack);
        var product = await t.ProductAsync("Low", Guid.CreateVersion7(), stock: 1);
        await EvaluateAsync(t.Id, LowStock, [product]);
        var id = await AlarmOfAsync(t.Manager, product);

        // Viewer and an administrator with DenyAlarms see the alarm but may not handle it.
        foreach (var client in new[] { t.As(Guid.CreateVersion7(), SampleRoles.Viewer), t.As(Guid.CreateVersion7(), TestRoles.AlarmMuted) })
        {
            var seen = await (await client.GetAsync($"/api/alarms/{id}")).Json();
            Assert.False(seen.GetProperty("alarm").GetProperty("canHandle").GetBoolean());
            await (await client.PostJson($"/api/alarms/{id}/ack", "{}")).Problem(HttpStatusCode.Forbidden);
            await (await client.PostJson($"/api/alarms/{id}/shelve", """{"minutes":5}""")).Problem(HttpStatusCode.Forbidden);
        }

        var shelved = await (await t.Manager.PostJson($"/api/alarms/{id}/shelve", """{"minutes":30,"comment":"maintenance"}""")).Json();
        Assert.True(shelved.GetProperty("alarm").GetProperty("shelved").GetBoolean());
        await (await t.Manager.PostJson($"/api/alarms/{id}/shelve", """{"minutes":999999}""")).Problem(HttpStatusCode.BadRequest);
        await (await t.Manager.PostJson($"/api/alarms/{id}/unshelve", "{}")).Json();
        await (await t.Manager.PostJson($"/api/alarms/{id}/unshelve", "{}")).Problem(HttpStatusCode.Conflict);

        var acked = await (await t.Manager.PostJson($"/api/alarms/{id}/ack", """{"comment":"ordering more"}""")).Json();
        Assert.Equal("acknowledged", acked.GetProperty("alarm").GetProperty("state").GetString());
        Assert.Contains(acked.GetProperty("events").EnumerateArray(),
            e => e.GetProperty("kind").GetString() == "ack" && e.GetProperty("comment").GetString() == "ordering more");

        // Restocked: the acknowledged alarm clears and closes; closed alarms take no further acknowledgement.
        await (await t.Manager.PatchJson(Http.DataUrl(Product.EntityId, product), """{"stock":40}""")).Json();
        Assert.Equal(1, (await EvaluateAsync(t.Id, LowStock, [product])).Cleared);
        var closed = await (await t.Manager.GetAsync($"/api/alarms/{id}")).Json();
        Assert.Equal("closed", closed.GetProperty("alarm").GetProperty("state").GetString());
        await (await t.Manager.PostJson($"/api/alarms/{id}/ack", "{}")).Problem(HttpStatusCode.Conflict);
        Assert.Empty(await ItemsAsync(t.Manager, "?state=open"));
        Assert.Single(await ItemsAsync(t.Manager, "?state=closed"));

        var audited = await stack.AdminScalarAsync(
            $"SELECT count(*) FROM keel.audit_log WHERE tenant_id = '{t.Id}' AND entity_id = 'Keel.Alarm' AND object_id = '{id}'");
        Assert.True(int.Parse(audited, System.Globalization.CultureInfo.InvariantCulture) >= 5, audited);
    }

    [Fact]
    public async Task TelemetryAlarms_FollowTheReadingPermissions()
    {
        var t = new Tenant(stack);
        var warehouse = (await (await t.Manager.PostJson(Http.DataUrl(Warehouse.EntityId), """{"name":"W","code":"W1"}""")).Json(HttpStatusCode.Created))
            .GetProperty("Id").GetGuid();
        async Task<Guid> CreateDevice(string name, Guid? id = null)
        {
            var key = id is { } k ? $"\"id\":\"{k}\"," : "";
            return (await (await t.Manager.PostJson(Http.DataUrl(Device.EntityId), $$"""{{{key}}"name":"{{name}}","serialNumber":"SN-{{name}}","warehouseId":"{{warehouse}}"}"""))
                .Json(HttpStatusCode.Created)).GetProperty("Id").GetGuid();
        }
        var visible = await CreateDevice("Visible");
        Assert.Equal(TestRoles.HiddenDevice, await CreateDevice("Hidden", TestRoles.HiddenDevice));
        var start = new DateTimeOffset(DateTimeOffset.UtcNow.UtcTicks / TimeSpan.TicksPerMinute * TimeSpan.TicksPerMinute, TimeSpan.Zero).AddMinutes(-10);
        var rows = new List<string>();
        for (var i = 0; i < 10; i++)
            foreach (var device in new[] { visible, TestRoles.HiddenDevice })
                rows.Add($$"""{"deviceId":"{{device}}","metric":"t","value":95.5,"quality":1,"timestamp":"{{start.AddSeconds(i * 30).UtcDateTime:O}}"}""");
        var ingest = t.As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator);
        await (await ingest.PostJson($"/api/telemetry/{SensorReading.EntityId}", "[" + string.Join(',', rows) + "]")).Json(HttpStatusCode.Accepted);
        Assert.Equal(2, (await EvaluateAsync(t.Id, HighValue)).Raised);

        var operatorAlarms = await ItemsAsync(ingest);
        Assert.Equal(2, operatorAlarms.Count);
        Assert.All(operatorAlarms, a => Assert.Equal(95.5, a.GetProperty("value").GetDouble()));
        var hiddenAlarm = operatorAlarms.Single(a => a.GetProperty("scopeId").GetGuid() == TestRoles.HiddenDevice).GetProperty("id").GetGuid();

        // Readings of the hidden device are unreadable: its alarm (and its value) is invisible; the other one is visible.
        var watcher = t.As(Guid.CreateVersion7(), TestRoles.TrendWatcher);
        var seen = Assert.Single(await ItemsAsync(watcher));
        Assert.Equal(visible, seen.GetProperty("scopeId").GetGuid());
        await (await watcher.GetAsync($"/api/alarms/{hiddenAlarm}")).Problem(HttpStatusCode.NotFound);
        // Viewer: SensorReading denied ⇒ no telemetry alarm at all.
        Assert.Empty(await ItemsAsync(t.As(Guid.CreateVersion7(), SampleRoles.Viewer), $"?rule={HighValue}"));

        // A second evaluation is idempotent (dedup: one open alarm per rule and device).
        Assert.Equal(0, (await EvaluateAsync(t.Id, HighValue)).Raised);
        Assert.Equal(2, (await ItemsAsync(ingest)).Count);
    }

    [Fact]
    public async Task AlarmEvents_CarryNoValues_AndNoIdsForPerObjectReaders()
    {
        var t = new Tenant(stack);
        var owner = Guid.CreateVersion7();
        await stack.Factory.Services.GetRequiredService<LiveListener>().Listening.WaitAsync(TimeSpan.FromSeconds(30));
        await using var manager = await Open(t.Manager);
        await using var rep = await Open(t.As(owner, TestRoles.OwnAlarmHandler));
        await using var blind = await Open(t.As(Guid.CreateVersion7(), TestRoles.NoLowStockAlarm));
        var product = await t.ProductAsync("Secret-low", Guid.CreateVersion7(), price: 200m, cost: 123.45m, stock: 3);
        await EvaluateAsync(t.Id, LowStock, [product]);

        var raise = await manager.NextAsync("alarm", TimeSpan.FromSeconds(15));
        Assert.True(raise is not null, manager.Raw);
        using (var doc = JsonDocument.Parse(raise.Data))
        {
            Assert.Equal(["op", "id", "severity", "self"], doc.RootElement.EnumerateObject().Select(p => p.Name));
            Assert.Equal("raise", doc.RootElement.GetProperty("op").GetString());
            Assert.Equal("critical", doc.RootElement.GetProperty("severity").GetString());
        }
        Assert.DoesNotContain("123.45", manager.Raw, StringComparison.Ordinal);
        Assert.DoesNotContain("Secret-low", manager.Raw, StringComparison.Ordinal);

        var change = await rep.NextAsync("alarm", TimeSpan.FromSeconds(15));
        Assert.True(change is not null, rep.Raw);
        Assert.Equal("""{"op":"change","id":null,"severity":null,"self":false}""", change.Data);
        Assert.True(await blind.NextAsync("alarm", TimeSpan.FromMilliseconds(800)) is null, blind.Raw);
    }

    private static async Task<SseStream> Open(HttpClient client)
    {
        var stream = await SseStream.OpenAsync(client);
        Assert.Equal(HttpStatusCode.OK, stream.Response.StatusCode);
        Assert.Equal("hello", (await stream.NextAsync())?.Event);
        return stream;
    }
}
