using Keel.AspNetCore;
using Keel.AspNetCore.Alarms;
using Keel.Data.Postgres;
using Keel.Data.Postgres.Alarms;
using Microsoft.Extensions.DependencyInjection;

namespace Keel.Integration.Tests;

/// <summary>
/// <see cref="AlarmEngine.ReplayAsync"/> re-evaluates every tenant and rule from scratch, so it must not run while other classes create
/// products or evaluate rules in their tenants: the collection is not parallelized with the rest of the suite.
/// </summary>
[CollectionDefinition(nameof(AlarmReplayCollection), DisableParallelization = true)]
public sealed class AlarmReplayCollection;

/// <summary>
/// <see cref="AlarmEngine.ReplayAsync"/> against the real host: historic telemetry that arrived after a pass had already moved the watermark
/// to now raises its historic alarm on replay; an open alarm stays active (no second raise) and clears normally; a rule whose lock another
/// evaluator holds is retried until it was evaluated.
/// </summary>
[Collection(nameof(AlarmReplayCollection))]
public sealed class AlarmReplayTests(KeelStack stack)
{
    private static readonly string HighValue = SensorReading.EntityId + ".HighValue";
    private static readonly string LowStock = Product.EntityId + ".LowStock";

    private KeelRuntime Runtime => stack.Factory.Services.GetRequiredService<KeelRuntime>();

    private async Task<AlarmPassResult> EvaluateAsync(Guid tenant, string ruleId)
    {
        var rule = Runtime.AlarmRules[ruleId];
        for (var attempt = 0; ; attempt++)
        {
            var result = rule.IsTelemetry
                ? await Runtime.AlarmEngine.EvaluateTelemetryAsync(tenant, rule, CancellationToken.None)
                : await Runtime.AlarmEngine.EvaluateEntityAsync(tenant, rule, null, CancellationToken.None);
            if (result.Locked || attempt > 50) return result;
            await Task.Delay(100);
        }
    }

    private static async Task<List<JsonElement>> AlarmsAsync(HttpClient client, string rule)
    {
        var page = await (await client.GetAsync("/api/alarms?rule=" + Uri.EscapeDataString(rule))).Json();
        return [.. page.GetProperty("items").EnumerateArray()];
    }

    private static async Task IngestAsync(HttpClient client, Guid device, DateTimeOffset start, int count, double value)
    {
        var rows = new List<string>();
        for (var i = 0; i < count; i++)
            rows.Add($$"""{"deviceId":"{{device}}","metric":"t","value":{{Http.Inv((decimal)value)}},"quality":1,"timestamp":"{{start.AddSeconds(i * 30).UtcDateTime:O}}"}""");
        await (await client.PostJson($"/api/telemetry/{SensorReading.EntityId}", "[" + string.Join(',', rows) + "]")).Json(HttpStatusCode.Accepted);
    }

    private static async Task<Guid> DeviceAsync(Tenant t)
    {
        var warehouse = (await (await t.Manager.PostJson(Http.DataUrl(Warehouse.EntityId), """{"name":"W","code":"W1"}""")).Json(HttpStatusCode.Created))
            .GetProperty("Id").GetGuid();
        return (await (await t.Manager.PostJson(Http.DataUrl(Device.EntityId), $$"""{"name":"Replay","serialNumber":"SN-Replay","warehouseId":"{{warehouse}}"}"""))
            .Json(HttpStatusCode.Created)).GetProperty("Id").GetGuid();
    }

    [Fact]
    public async Task Replay_RaisesHistoricAlarms_BehindTheWatermark_KeepsOpenOnesActive_AndClearsThem()
    {
        var t = new Tenant(stack);
        var device = await DeviceAsync(t);
        var ingest = t.As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator);
        // An early pass (before the readings arrived) moves the watermark to now − lag.
        Assert.True((await EvaluateAsync(t.Id, HighValue)).WatermarkMs is not null);

        var minute = new DateTimeOffset(DateTimeOffset.UtcNow.UtcTicks / TimeSpan.TicksPerMinute * TimeSpan.TicksPerMinute, TimeSpan.Zero);
        await IngestAsync(ingest, device, minute.AddMinutes(-20), 10, 95.5); // 5 minutes above 90
        Assert.Equal(0, (await EvaluateAsync(t.Id, HighValue)).Raised); // behind the watermark: a normal pass never sees them
        Assert.Empty(await AlarmsAsync(ingest, HighValue));

        await Runtime.AlarmEngine.ReplayAsync(CancellationToken.None);
        var raised = Assert.Single(await AlarmsAsync(ingest, HighValue));
        Assert.Equal(device, raised.GetProperty("scopeId").GetGuid());
        Assert.Equal("active", raised.GetProperty("state").GetString());
        Assert.Equal(95.5, raised.GetProperty("value").GetDouble());
        Assert.True(raised.GetProperty("raisedAt").GetDateTimeOffset() < minute.AddMinutes(-10), raised.GetRawText()); // the historic time

        // Replaying again: the open alarm stays the one active instance (no second raise, no extra occurrence).
        await Runtime.AlarmEngine.ReplayAsync(CancellationToken.None);
        var still = Assert.Single(await AlarmsAsync(ingest, HighValue));
        Assert.Equal(raised.GetProperty("id").GetGuid(), still.GetProperty("id").GetGuid());
        Assert.Equal("active", still.GetProperty("state").GetString());
        Assert.Equal(1, still.GetProperty("occurrences").GetInt32());

        // Normal readings after the high ones (still behind the watermark): the replay clears the open alarm.
        await IngestAsync(ingest, device, minute.AddMinutes(-12), 6, 50);
        await Runtime.AlarmEngine.ReplayAsync(CancellationToken.None);
        var cleared = Assert.Single(await AlarmsAsync(ingest, HighValue));
        Assert.Equal(raised.GetProperty("id").GetGuid(), cleared.GetProperty("id").GetGuid());
        Assert.Equal("cleared", cleared.GetProperty("state").GetString());
    }

    [Fact]
    public async Task Replay_RetriesARuleWhoseLockAnotherEvaluatorHolds()
    {
        var t = new Tenant(stack);
        var product = await t.ProductAsync("Replay-low", Guid.CreateVersion7(), stock: 1);
        var rule = Runtime.AlarmRules[LowStock];

        // Another evaluator holds the rule's lock in this tenant (transaction-level advisory lock, as AlarmEngine takes it).
        var holder = KeelSession.CreateSystem(Runtime.Postgres, t.Id, "test lock holder", DateTimeOffset.UtcNow);
        Task replay;
        try
        {
            await PgAlarmStore.LockKeyAsync(holder, "keel.alarm:" + t.Id.ToString("N") + ":" + rule.Id);
            Assert.False((await Runtime.AlarmEngine.EvaluateEntityAsync(t.Id, rule, null, CancellationToken.None)).Locked); // busy
            replay = Runtime.AlarmEngine.ReplayAsync(CancellationToken.None);
            await Task.Delay(TimeSpan.FromSeconds(1.5));
            Assert.Empty(await AlarmsAsync(t.Manager, LowStock)); // not evaluated while the lock is held
        }
        finally
        {
            await holder.DisposeAsync(); // rolls back: the lock is released
        }
        await replay.WaitAsync(TimeSpan.FromSeconds(60));
        var alarm = Assert.Single(await AlarmsAsync(t.Manager, LowStock));
        Assert.Equal(product, alarm.GetProperty("scopeId").GetGuid());
    }
}
