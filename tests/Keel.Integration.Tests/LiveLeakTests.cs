using System.Net.Http.Headers;
using System.Text;
using Keel.AspNetCore.Live;
using Keel.TestSupport;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Keel.Integration.Tests;

/// <summary>
/// Leak and isolation tests of <c>GET /api/events</c> against the real host (PostgreSQL NOTIFY transport, design 5b §5): tenant isolation
/// (also across two nodes on one database), no data on the wire, the member-change oracle, criteria-scoped readers without ids, unreadable
/// entities, rolled-back writes and <c>self</c>. "Nothing delivered" is asserted after a witness stream (same host) received the change:
/// the hub fans out one batch to every subscriber in one call. Streams are opened before a test's first write: NOTIFY is delivered
/// asynchronously, so a write committed before a stream opened may still reach it afterwards (and would be read as the next event).
/// Once open, a stream receives commits in commit order (one LISTEN connection, synchronous fan-out).
/// </summary>
public sealed class LiveLeakTests(KeelStack stack)
{
    private static readonly TimeSpan Silence = TimeSpan.FromMilliseconds(800);

    private static async Task<SseStream> OpenAsync(HttpClient client, WebApplicationFactory<Program> host)
    {
        await host.Services.GetRequiredService<LiveListener>().Listening.WaitAsync(TimeSpan.FromSeconds(30));
        var stream = await SseStream.OpenAsync(client);
        Assert.Equal(HttpStatusCode.OK, stream.Response.StatusCode);
        Assert.Equal("hello", (await stream.NextAsync())?.Event);
        return stream;
    }

    private Task<SseStream> OpenAsync(HttpClient client) => OpenAsync(client, stack.Factory);

    private static async Task<JsonElement> ChangeAsync(SseStream stream)
    {
        var e = await stream.NextAsync("change", TimeSpan.FromSeconds(15));
        Assert.True(e is not null, "No change event arrived. Received so far:\n" + stream.Raw);
        using var doc = JsonDocument.Parse(e.Data);
        Assert.Equal(["entity", "op", "ids", "versions", "self"], doc.RootElement.EnumerateObject().Select(p => p.Name));
        return doc.RootElement.Clone();
    }

    private static async Task AssertSilentAsync(SseStream stream) =>
        Assert.True(await stream.NextAsync("change", Silence) is null, "Unexpected event:\n" + stream.Raw);

    private static Guid? FirstId(JsonElement change) =>
        change.GetProperty("ids").ValueKind == JsonValueKind.Array ? change.GetProperty("ids")[0].GetGuid() : null;

    private static void AssertChange(JsonElement change, string op, Guid id)
    {
        Assert.Equal(Product.EntityId, change.GetProperty("entity").GetString());
        Assert.Equal(op, change.GetProperty("op").GetString());
        Assert.Equal(id, FirstId(change));
    }

    private static async Task PatchAsync(HttpClient client, Guid id, string json, HttpStatusCode expected = HttpStatusCode.OK, string? version = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Patch, Http.DataUrl(Product.EntityId, id))
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        if (version is not null) request.Headers.IfMatch.Add(new EntityTagHeaderValue("\"" + version + "\""));
        var response = await client.SendAsync(request);
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    [Fact]
    public async Task OtherTenantsCommits_AreNeverDelivered_AlsoAcrossNodes()
    {
        var a = new Tenant(stack);
        var b = new Tenant(stack);
        await using var subscriberA = await OpenAsync(a.Manager);
        await using var witnessB = await OpenAsync(b.Manager);
        await using var node2 = stack.Factory.WithWebHostBuilder(_ => { });
        var node2Client = node2.CreateClient();
        node2Client.DefaultRequestHeaders.Authorization = a.Manager.DefaultRequestHeaders.Authorization;
        await using var subscriberA2 = await OpenAsync(node2Client, node2);

        var foreign = await b.CategoryAsync("Foreign");
        Assert.Equal(foreign, FirstId(await ChangeAsync(witnessB)));
        var own = await a.CategoryAsync("Own");
        // Barrier: the first event tenant A's subscribers see is their own commit, on both nodes.
        Assert.Equal(own, FirstId(await ChangeAsync(subscriberA)));
        Assert.Equal(own, FirstId(await ChangeAsync(subscriberA2)));
        Assert.DoesNotContain(foreign.ToString(), subscriberA.Raw + subscriberA2.Raw);
    }

    [Fact]
    public async Task Events_CarryNoValues()
    {
        var t = new Tenant(stack);
        var salesUser = Guid.CreateVersion7();
        var id = await t.ProductAsync("ZebraMarker", salesUser, price: 20m, cost: 5m);
        await using var manager = await OpenAsync(t.Manager);
        await using var sales = await OpenAsync(t.As(salesUser, SampleRoles.Sales));
        await using var viewer = await OpenAsync(t.As(Guid.CreateVersion7(), SampleRoles.Viewer));
        await using var rep = await OpenAsync(t.As(salesUser, SampleRoles.SalesRep));

        await PatchAsync(t.Manager, id, """{"price":987654.321,"name":"ZebraMarker2"}""");
        foreach (var stream in new[] { manager, sales, viewer, rep })
        {
            var change = await ChangeAsync(stream);
            // The product's creation may reach a stream opened just after the insert (NOTIFY is delivered asynchronously): skip it.
            if (change.GetProperty("op").GetString() == "create") change = await ChangeAsync(stream);
            Assert.Equal((Product.EntityId, "update"), (change.GetProperty("entity").GetString(), change.GetProperty("op").GetString()));
            Assert.DoesNotContain("987654.32", stream.Raw); // with the point: digits alone may occur in a GUID or timestamp
            Assert.DoesNotContain("Zebra", stream.Raw);
            Assert.DoesNotContain(t.ManagerId.ToString(), stream.Raw); // the actor is never forwarded
        }
    }

    [Fact]
    public async Task ChangesOfUnreadableMembersOnly_AreNotDelivered()
    {
        var t = new Tenant(stack);
        await using var manager = await OpenAsync(t.Manager);
        await using var blind = await OpenAsync(t.As(Guid.CreateVersion7(), TestRoles.StampBlind));
        await using var sales = await OpenAsync(t.As(Guid.CreateVersion7(), SampleRoles.Sales));
        var id = await t.ProductAsync("Oracle", Guid.CreateVersion7(), price: 20m, cost: 5m);
        foreach (var stream in new[] { manager, blind, sales }) AssertChange(await ChangeAsync(stream), "create", id);

        await PatchAsync(t.Manager, id, """{"cost":6}""");
        Assert.Equal(id, FirstId(await ChangeAsync(manager)));
        await AssertSilentAsync(blind);
        // Deviation from the design's example: ProductLogic also moves UpdatedAt, which Sales can read (and could poll), so Sales hears it.
        Assert.Equal(id, FirstId(await ChangeAsync(sales)));

        await PatchAsync(t.Manager, id, """{"price":21}""");
        Assert.Equal(id, FirstId(await ChangeAsync(blind)));
    }

    [Fact]
    public async Task CriteriaScopedReaders_GetEntityWideEvents_WithoutIds()
    {
        var t = new Tenant(stack);
        var repUser = Guid.CreateVersion7();
        await using var manager = await OpenAsync(t.Manager);
        await using var rep = await OpenAsync(t.As(repUser, SampleRoles.SalesRep));
        var mine = await t.ProductAsync("Mine", repUser, price: 20m, cost: 5m);
        var theirs = await t.ProductAsync("Theirs", Guid.CreateVersion7(), price: 20m, cost: 5m);

        await PatchAsync(t.Manager, mine, """{"price":22}""");
        await PatchAsync(t.Manager, theirs, """{"price":23}""");
        foreach (var (op, id) in new[] { ("create", mine), ("create", theirs), ("update", mine), ("update", theirs) })
            AssertChange(await ChangeAsync(manager), op, id);
        foreach (var op in new[] { "create", "create", "update", "update" })
        {
            var change = await ChangeAsync(rep);
            Assert.Equal(op, change.GetProperty("op").GetString());
            Assert.Equal(JsonValueKind.Null, change.GetProperty("ids").ValueKind);
            Assert.Equal(JsonValueKind.Null, change.GetProperty("versions").ValueKind);
        }
        Assert.DoesNotContain(theirs.ToString(), rep.Raw);
        Assert.DoesNotContain(mine.ToString(), rep.Raw);
    }

    [Fact]
    public async Task UnreadableEntities_AreNotDelivered()
    {
        var t = new Tenant(stack);
        await using var manager = await OpenAsync(t.Manager);
        await using var telemetry = await OpenAsync(t.As(Guid.CreateVersion7(), SampleRoles.TelemetryOperator));
        await using var categoryBlind = await OpenAsync(t.As(Guid.CreateVersion7(), TestRoles.CategoryBlind));

        var product = await t.ProductAsync("Hidden", Guid.CreateVersion7());
        Assert.Equal(product, FirstId(await ChangeAsync(manager)));
        var category = await t.CategoryAsync("Hidden");
        Assert.Equal(category, FirstId(await ChangeAsync(manager)));
        await AssertSilentAsync(telemetry);
        Assert.Equal(product, FirstId(await ChangeAsync(categoryBlind))); // products yes, categories no
        await AssertSilentAsync(categoryBlind);
    }

    [Fact]
    public async Task FailedAndConflictingWrites_EmitNothing()
    {
        var t = new Tenant(stack);
        await using var manager = await OpenAsync(t.Manager);
        var id = await t.ProductAsync("Rollback", Guid.CreateVersion7(), price: 20m, cost: 5m);
        var version = (await t.GetAsync(Product.EntityId, id)).GetProperty("$version").GetString()!;
        await PatchAsync(t.Manager, id, """{"stock":3}""");
        AssertChange(await ChangeAsync(manager), "create", id);
        AssertChange(await ChangeAsync(manager), "update", id);

        await PatchAsync(t.Manager, id, """{"price":1}""", HttpStatusCode.BadRequest); // below cost: validation fails
        await PatchAsync(t.Manager, id, """{"price":30}""", HttpStatusCode.Conflict, version); // stale If-Match
        var barrier = await t.CategoryAsync("Barrier");
        var first = await ChangeAsync(manager);
        Assert.Equal((Category.EntityId, barrier), (first.GetProperty("entity").GetString(), FirstId(first)));
    }

    [Fact]
    public async Task Self_IsTrueOnlyOnTheActorsOwnStreams()
    {
        var t = new Tenant(stack);
        var other = Guid.CreateVersion7();
        await using var actor = await OpenAsync(t.Manager);
        await using var colleague = await OpenAsync(t.As(other, SampleRoles.Manager));
        await t.CategoryAsync("Self");
        Assert.True((await ChangeAsync(actor)).GetProperty("self").GetBoolean());
        Assert.False((await ChangeAsync(colleague)).GetProperty("self").GetBoolean());
    }
}
