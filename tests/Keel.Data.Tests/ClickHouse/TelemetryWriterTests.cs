using System.Diagnostics;
using Keel.Data.ClickHouse;
using static Keel.Data.Tests.ClickHouse.ClickHouseTests;

namespace Keel.Data.Tests.ClickHouse;

public sealed class TelemetryWriterTests(ClickHouseFixture ch)
{
    private static readonly DateTimeOffset T0 = ClickHouseTests.RecentDay; // Signal rows: recent enough for its 30-day TTL

    private Task<string> CountAsync(CriteriaContext ctx) =>
        ch.Client.QueryScalarAsync($"SELECT count() FROM probe.signal WHERE tenant_id = '{ctx.TenantId}'");

    private static async Task Until(Func<bool> condition, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.Elapsed > timeout) throw new TimeoutException("Condition not met.");
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task Flushes_full_batches_immediately_and_the_rest_on_FlushAsync()
    {
        var ctx = NewContext();
        await using var writer = new TelemetryWriter<Signal>(ch.Client, new TelemetryWriterOptions { MaxBatchRows = 100, FlushInterval = TimeSpan.FromHours(1) });
        for (var i = 0; i < 250; i++) await writer.WriteAsync(ctx.TenantId, Full(Guid.NewGuid(), T0.AddSeconds(i)));
        await Until(() => writer.WrittenRows == 200, TimeSpan.FromSeconds(10));
        Assert.Equal("200", await CountAsync(ctx));
        await writer.FlushAsync();
        Assert.Equal(250, writer.WrittenRows);
        Assert.Equal("250", await CountAsync(ctx));
    }

    [Fact]
    public async Task Flushes_on_the_interval_and_on_dispose()
    {
        var ctx = NewContext();
        var writer = new TelemetryWriter<Signal>(ch.Client, new TelemetryWriterOptions { MaxBatchRows = 10_000, FlushInterval = TimeSpan.FromMilliseconds(150) });
        for (var i = 0; i < 3; i++) Assert.True(writer.TryWrite(ctx.TenantId, Nulls(Guid.NewGuid(), T0)));
        await Until(() => writer.WrittenRows == 3, TimeSpan.FromSeconds(10));
        Assert.Equal("3", await CountAsync(ctx));

        var other = NewContext();
        await writer.WriteAsync(other.TenantId, Nulls(Guid.NewGuid(), T0));
        await writer.DisposeAsync(); // drains the buffer
        Assert.Equal("1", await CountAsync(other));
    }

    [Fact]
    public async Task Failed_batches_are_retried_with_the_same_token_and_reported()
    {
        var ctx = NewContext();
        var failures = 0;
        using var http = new HttpClient();
        var broken = new ClickHouseClient(http, new ClickHouseOptions { Endpoint = ch.Endpoint, User = "keel", Password = "wrong" });
        await using (var writer = new TelemetryWriter<Signal>(broken, new TelemetryWriterOptions
        {
            MaxAttempts = 2, RetryDelay = TimeSpan.FromMilliseconds(10), OnBatchFailed = (_, rows) => Interlocked.Add(ref failures, rows),
        }))
        {
            await writer.WriteAsync(ctx.TenantId, Nulls(Guid.NewGuid(), T0));
            await writer.FlushAsync();
            Assert.Equal(0, writer.WrittenRows);
        }
        Assert.Equal(1, failures);
        Assert.Equal("0", await CountAsync(ctx));
    }

    [Fact]
    public async Task A_row_that_cannot_be_encoded_is_dropped_alone()
    {
        var ctx = NewContext();
        var rejected = 0;
        await using (var writer = new TelemetryWriter<Signal>(ch.Client, new TelemetryWriterOptions
        {
            OnBatchFailed = (ex, rows) => { Assert.IsType<ArgumentException>(ex); Interlocked.Add(ref rejected, rows); },
        }))
        {
            await writer.WriteAsync(ctx.TenantId, Full(Guid.NewGuid(), T0));
            var bad = Full(Guid.NewGuid(), T0);
            bad.Amount = 1.23456m; // Decimal(18, 4) cannot hold it exactly
            await writer.WriteAsync(ctx.TenantId, bad);
            await writer.WriteAsync(ctx.TenantId, Nulls(Guid.NewGuid(), T0));
            await writer.FlushAsync();
            Assert.Equal(2, writer.WrittenRows);
        }
        Assert.Equal(1, rejected);
        Assert.Equal("2", await CountAsync(ctx));
    }

    [Fact]
    public async Task Json_array_ingest_validates_permissions_and_is_idempotent_per_key()
    {
        var ctx = NewContext();
        var entity = SensorReading.Descriptor;
        var device = Guid.NewGuid();
        var body = Utf8($$"""
            [{"DeviceId":"{{device}}","Metric":"temp","Value":21.5,"Quality":1,"Timestamp":"2026-11-21T10:00:00Z"},
             {"deviceId":"{{device}}","metric":"temp","value":22,"timestamp":"2026-11-21T10:01:00.250Z"}]
            """);
        var operatorPerms = As(entity, SampleRoles.TelemetryOperator);
        Assert.Equal(2, await TelemetryIngest.IngestAsync(ch.Client, body, entity, operatorPerms, ctx, "request-1"));
        Assert.Equal(2, await TelemetryIngest.IngestAsync(ch.Client, body, entity, operatorPerms, ctx, "request-1")); // client retry
        Assert.Equal("2", await ch.Client.QueryScalarAsync($"SELECT count() FROM telemetry.sensor_reading WHERE tenant_id = '{ctx.TenantId}'"));

        using var rows = await Json(w => ch.Executor.QueryAsync(entity, new QueryRequest
        {
            From = new DateTimeOffset(2026, 11, 21, 0, 0, 0, TimeSpan.Zero), To = new DateTimeOffset(2026, 11, 22, 0, 0, 0, TimeSpan.Zero),
            Sort = [new SortSpec(SensorReading.Fields.Timestamp)],
        }, operatorPerms, ctx, w));
        Assert.Equal(
            $$"""{"rows":[{"DeviceId":"{{device}}","Metric":"temp","Value":21.5,"Quality":1,"Timestamp":"2026-11-21T10:00:00Z"},{"DeviceId":"{{device}}","Metric":"temp","Value":22,"Quality":0,"Timestamp":"2026-11-21T10:01:00.25Z"}],"next":null}""",
            rows.RootElement.GetRawText());

        await Assert.ThrowsAsync<KeelForbiddenException>(() => TelemetryIngest.IngestAsync(ch.Client, body, entity, As(entity, SampleRoles.Viewer), ctx));
        var missingTime = Utf8($$"""[{"DeviceId":"{{device}}","Metric":"m","Value":1}]""");
        Assert.Contains("Timestamp", (await Assert.ThrowsAsync<KeelQueryException>(() =>
            TelemetryIngest.IngestAsync(ch.Client, missingTime, entity, operatorPerms, ctx))).Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<KeelQueryException>(() => TelemetryIngest.IngestAsync(ch.Client, Utf8("{}"), entity, operatorPerms, ctx));
        await Assert.ThrowsAsync<KeelQueryException>(() => TelemetryIngest.IngestAsync(ch.Client, Utf8("[{\"Bogus\":1}]"), entity, operatorPerms, ctx));
        Assert.Equal(0, await TelemetryIngest.IngestAsync(ch.Client, Utf8("[]"), entity, operatorPerms, ctx));
    }

    [Theory]
    [InlineData("9999-12-31T00:00:00Z")]   // beyond DateTime64(3); used to create partition 999912 in the shared table
    [InlineData("0001-01-01T00:00:00Z")]   // before DateTime64(3); used to create partition 101
    [InlineData("2026-12-04T10:46:00Z")]   // 16 minutes ahead of the request clock (allowed skew: 15 minutes)
    [InlineData("2025-12-04T10:29:00Z")]   // older than the entity's 365-day TTL
    public async Task Ingest_rejects_times_outside_the_server_window_and_writes_nothing(string time)
    {
        var ctx = NewContext();
        var entity = SensorReading.Descriptor;
        var body = Utf8($$"""
            [{"DeviceId":"{{Guid.NewGuid()}}","Metric":"temp","Value":1,"Timestamp":"2026-12-01T00:00:00Z"},
             {"DeviceId":"{{Guid.NewGuid()}}","Metric":"temp","Value":1,"Timestamp":"{{time}}"}]
            """);
        var ex = await Assert.ThrowsAsync<KeelQueryException>(() =>
            TelemetryIngest.IngestAsync(ch.Client, body, entity, As(entity, SampleRoles.TelemetryOperator), ctx));
        Assert.Contains("Row 2: 'Timestamp' must be between 2025-12-04T10:30:00Z and 2026-12-04T10:45:00Z", ex.Message, StringComparison.Ordinal);
        Assert.Equal("0", await ch.Client.QueryScalarAsync($"SELECT count() FROM telemetry.sensor_reading WHERE tenant_id = '{ctx.TenantId}'"));
    }

    [Fact]
    public async Task Ingest_accepts_the_window_edges_and_caps_distinct_months_per_request()
    {
        var ctx = NewContext();
        var entity = SensorReading.Descriptor;
        var op = As(entity, SampleRoles.TelemetryOperator);
        string Row(DateTimeOffset at) => $$"""{"DeviceId":"{{Guid.NewGuid()}}","Metric":"m","Value":1,"Timestamp":"{{at:O}}"}""";
        Assert.Equal(2, await TelemetryIngest.IngestAsync(ch.Client, Utf8("[" + Row(Now.AddDays(-364)) + "," + Row(Now.AddMinutes(15)) + "]"), entity, op, ctx));

        // A wider configured window still keeps one request below ClickHouse's max_partitions_per_insert_block.
        var wide = new TelemetryIngestLimits { MaxAge = TimeSpan.FromDays(3650) };
        var months = "[" + string.Join(",", Enumerable.Range(0, 25).Select(i => Row(Now.AddMonths(-i)))) + "]";
        Assert.Contains("At most 24 distinct months", (await Assert.ThrowsAsync<KeelQueryException>(() =>
            TelemetryIngest.IngestAsync(ch.Client, Utf8(months), entity, op, ctx, limits: wide))).Message, StringComparison.Ordinal);
        // The rejected batch wrote nothing: only the +15 min row is near the test clock (its i = 0 row would make this 2). The -364 day
        // row is not counted because a TTL merge (TtlDays = 365, against the real clock) may already have removed it.
        Assert.Equal("1", await ch.Client.QueryScalarAsync(
            $"SELECT count() FROM telemetry.sensor_reading WHERE tenant_id = '{ctx.TenantId}' AND timestamp >= toDateTime64('{Now.AddDays(-1):yyyy-MM-dd HH:mm:ss}', 3, 'UTC')"));
        var window = TelemetryIngestLimits.Default.Window(Signal.Descriptor, Now); // Signal: TTL 30 days
        Assert.Equal((Now.AddDays(-30), Now.AddMinutes(15)), window);
    }
}
