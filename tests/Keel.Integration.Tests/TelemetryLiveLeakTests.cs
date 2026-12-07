using System.Text;
using Keel.AspNetCore;
using Keel.AspNetCore.Live;
using Keel.TestSupport;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Keel.Integration.Tests;

/// <summary>
/// Live telemetry against the real host (ClickHouse ingest, PostgreSQL relay): a subscriber sees exactly the rows it may read (row-level
/// telemetry deny of <see cref="TestRoles.TrendWatcher"/>), a member-denied field is rejected at subscribe time, other tenants' rows never
/// arrive, only the stream's own user may change its subscriptions, and rows ingested on one node reach subscribers on another.
/// Every test uses fresh tenants (the seeded telemetry counts of <see cref="TelemetryLeakTests"/> stay untouched).
/// </summary>
public sealed class TelemetryLiveLeakTests(KeelStack stack)
{
    private const string IngestUrl = $"/api/telemetry/{SensorReading.EntityId}";
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(15);

    private static async Task<(SseStream Stream, string Connection)> OpenAsync(HttpClient client, WebApplicationFactory<Program> host)
    {
        await host.Services.GetRequiredService<LiveListener>().Listening.WaitAsync(TimeSpan.FromSeconds(30));
        var stream = await SseStream.OpenAsync(client);
        Assert.Equal(HttpStatusCode.OK, stream.Response.StatusCode);
        var hello = await stream.NextAsync();
        Assert.Equal("hello", hello?.Event);
        using var doc = JsonDocument.Parse(hello!.Data);
        return (stream, doc.RootElement.GetProperty("connection").GetString()!);
    }

    private static async Task<HttpResponseMessage> PutAsync(HttpClient client, string connection, string items) =>
        await client.PutAsync("/api/live/subscriptions",
            new StringContent($$"""{"connection":"{{connection}}","items":{{items}}}""", Encoding.UTF8, "application/json"));

    private static async Task<JsonElement> SubscribeAsync(HttpClient client, string connection, string items) =>
        await (await PutAsync(client, connection, items)).Json();

    private static async Task<JsonElement> FrameAsync(SseStream stream)
    {
        var e = await stream.NextAsync("telemetry", Wait);
        Assert.True(e is not null, "No telemetry event arrived. Received so far:\n" + stream.Raw);
        using var doc = JsonDocument.Parse(e.Data);
        return doc.RootElement.Clone();
    }

    private static string Reading(Guid device, double value, int quality = 192) =>
        $$"""{"deviceId":"{{device}}","metric":"temperature","value":{{value.ToString(System.Globalization.CultureInfo.InvariantCulture)}},"quality":{{quality}},"timestamp":"{{DateTimeOffset.UtcNow:O}}"}""";

    private static async Task IngestAsync(HttpClient client, params string[] rows) =>
        await (await client.PostJson(IngestUrl, "[" + string.Join(',', rows) + "]")).Json(HttpStatusCode.Accepted);

    private const string ByDevice = """[{"key":"v","entity":"Telemetry.SensorReading","fields":["Value"],"splitBy":"DeviceId","mode":"last","maxHz":10}]""";

    [Fact]
    public async Task Subscribers_SeeOnlyRowsTheyMayRead_AndNothingOfOtherTenants()
    {
        Assert.Equal("Telemetry.SensorReading", SensorReading.EntityId);
        var a = new Tenant(stack);
        var b = new Tenant(stack);
        var ingest = a.As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator);
        var watcherClient = a.As(Guid.CreateVersion7(), TestRoles.TrendWatcher);
        var foreignClient = b.As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator);
        var (all, allConnection) = await OpenAsync(ingest, stack.Factory);
        var (watcher, watcherConnection) = await OpenAsync(watcherClient, stack.Factory);
        var (foreign, foreignConnection) = await OpenAsync(foreignClient, stack.Factory);
        await using var _1 = all;
        await using var _2 = watcher;
        await using var _3 = foreign;

        var accepted = await SubscribeAsync(ingest, allConnection, ByDevice);
        Assert.Equal(["v"], accepted.GetProperty("accepted").EnumerateArray().Select(k => k.GetString()));
        var mixed = await SubscribeAsync(watcherClient, watcherConnection,
            """[{"key":"v","entity":"Telemetry.SensorReading","fields":["Value"],"splitBy":"DeviceId","mode":"window"},{"key":"q","entity":"Telemetry.SensorReading","fields":["Quality"],"mode":"last"}]""");
        Assert.Equal(["v"], mixed.GetProperty("accepted").EnumerateArray().Select(k => k.GetString()));
        var rejected = Assert.Single(mixed.GetProperty("rejected").EnumerateArray());
        Assert.Equal(("q", "Unknown or unreadable field 'Quality'."), (rejected.GetProperty("key").GetString(), rejected.GetProperty("reason").GetString()));
        await SubscribeAsync(foreignClient, foreignConnection, ByDevice);

        var visible = Guid.CreateVersion7();
        await IngestAsync(ingest, Reading(TestRoles.HiddenDevice, 11.25), Reading(visible, 22.5));
        var first = (await FrameAsync(all)).GetProperty("values");
        Assert.Equal(11.25, first.GetProperty($"Value|{TestRoles.HiddenDevice:D}")[0].GetDouble());
        Assert.Equal(22.5, first.GetProperty($"Value|{visible:D}")[0].GetDouble());
        var seen = (await FrameAsync(watcher)).GetProperty("values");
        Assert.Equal([$"Value|{visible:D}.min", $"Value|{visible:D}.max", $"Value|{visible:D}"], seen.EnumerateObject().Select(p => p.Name));

        // The other tenant's first frame is its own reading: nothing of tenant A was ever queued for it.
        var own = Guid.CreateVersion7();
        await IngestAsync(foreignClient, Reading(own, 33));
        Assert.Equal([$"Value|{own:D}"], (await FrameAsync(foreign)).GetProperty("values").EnumerateObject().Select(p => p.Name));
        Assert.DoesNotContain(visible.ToString(), foreign.Raw);
        Assert.DoesNotContain(TestRoles.HiddenDevice.ToString(), watcher.Raw);
        Assert.DoesNotContain("11.25", watcher.Raw);
    }

    [Fact]
    public async Task OnlyTheStreamsOwnUser_MayChangeItsSubscriptions()
    {
        var a = new Tenant(stack);
        var user = Guid.CreateVersion7();
        var client = a.As(user, SampleRoles.TelemetryOperator);
        var (stream, connection) = await OpenAsync(client, stack.Factory);
        await using var _ = stream;
        await (await PutAsync(a.As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator), connection, ByDevice)).Problem(HttpStatusCode.NotFound);
        await (await PutAsync(new Tenant(stack).As(user, SampleRoles.TelemetryOperator), connection, ByDevice)).Problem(HttpStatusCode.NotFound);
        await (await PutAsync(client, "0123456789abcdef0123456789abcdef", ByDevice)).Problem(HttpStatusCode.NotFound);
        Assert.Equal(HttpStatusCode.Unauthorized, (await PutAsync(stack.Anonymous(), connection, ByDevice)).StatusCode);
        await (await PutAsync(client, connection, """[{"key":"v","entity":"Telemetry.SensorReading","nope":1}]""")).Problem(HttpStatusCode.BadRequest);
        var cleared = await SubscribeAsync(client, connection, "[]");
        Assert.Empty(cleared.GetProperty("accepted").EnumerateArray());
    }

    [Fact]
    public async Task RowsIngestedOnOneNode_ReachSubscribersOnAnother()
    {
        var a = new Tenant(stack);
        var b = new Tenant(stack);
        await using var node2 = stack.Factory.WithWebHostBuilder(_ => { });
        var ingest = a.As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator);
        var remote = node2.CreateClient();
        remote.DefaultRequestHeaders.Authorization = ingest.DefaultRequestHeaders.Authorization;
        var foreignRemote = node2.CreateClient();
        foreignRemote.DefaultRequestHeaders.Authorization = b.As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator).DefaultRequestHeaders.Authorization;
        var (stream, connection) = await OpenAsync(remote, node2);
        var (foreign, foreignConnection) = await OpenAsync(foreignRemote, node2);
        await using var _1 = stream;
        await using var _2 = foreign;
        await SubscribeAsync(remote, connection, ByDevice);
        await SubscribeAsync(foreignRemote, foreignConnection, ByDevice);

        // The subscribing node announces its interest; the ingest node relays only once it heard it.
        var bus = stack.Factory.Services.GetRequiredService<KeelRuntime>().Live.Telemetry;
        var deadline = DateTime.UtcNow + Wait;
        while (!bus.Wants(a.Id, SensorReading.EntityId) && DateTime.UtcNow < deadline) await Task.Delay(50);
        Assert.True(bus.Wants(a.Id, SensorReading.EntityId));

        var device = Guid.CreateVersion7();
        await IngestAsync(ingest, Reading(device, 42.5));
        Assert.Equal(42.5, (await FrameAsync(stream)).GetProperty("values").GetProperty($"Value|{device:D}")[0].GetDouble());
        Assert.True(await foreign.NextAsync("telemetry", TimeSpan.FromSeconds(2)) is null, "Unexpected event:\n" + foreign.Raw);
    }
}
