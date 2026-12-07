using System.Net.Http.Headers;
using Keel.AspNetCore;
using Keel.AspNetCore.Auth;
using Keel.AspNetCore.Live;
using Keel.Metadata;
using Keel.Runtime.Live;
using Keel.Runtime.Security;
using Keel.Security;
using Keel.TestSupport;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Keel.AspNetCore.Tests;

/// <summary>
/// The SSE hub (limits, tenant routing, overflow ⇒ single reset, dispose) and <c>GET /api/events</c> (wire format, headers, heartbeat,
/// 404 when disabled, 401 without a token, reauth at the token's expiry, local transport after COMMIT).
/// </summary>
public sealed class LiveTests(ApiFixture api)
{
    private static readonly SecurityEngine Engine = new(ApiFixture.Registry, [.. Keel.Generated.KeelModules.All.SelectMany(m => m.Roles)]);
    private static readonly Guid TenantA = Guid.CreateVersion7(), TenantB = Guid.CreateVersion7();

    private static LiveHub Hub(int capacity = 256, int perUser = 5, int max = 5000) =>
        new(new KeelLiveOptions { QueueCapacity = capacity, MaxConnectionsPerUser = perUser, MaxConnections = max }, ApiFixture.Registry);

    private static CurrentUser User(Guid tenant, Guid? id = null, string role = SampleRoles.Manager) =>
        new(id ?? Guid.CreateVersion7(), tenant, "u", [role]);

    private static LiveBatch Batch(Guid tenant, Guid actor, Guid id) =>
        new(tenant, actor, [new LiveGroup(Product.EntityId, LiveOp.Update, [id], [7], [Product.Descriptor.FindMember("Price")!.Index])]);

    [Fact]
    public void Hub_RoutesBatchesToTheirTenantOnly_AndMarksSelf()
    {
        var hub = Hub();
        var actor = User(TenantA);
        using var a1 = hub.TryAdd(actor, Engine.For(actor), out _)!;
        var other = User(TenantA);
        using var a2 = hub.TryAdd(other, Engine.For(other), out _)!;
        var foreign = User(TenantB);
        using var b = hub.TryAdd(foreign, Engine.For(foreign), out _)!;
        var id = Guid.CreateVersion7();
        hub.Publish(Batch(TenantA, actor.UserId, id));
        Assert.True(a1.Reader.TryRead(out var own));
        Assert.Contains("\"self\":true", own.Data);
        Assert.True(a2.Reader.TryRead(out var seen));
        Assert.Equal($$"""{"entity":"Inventory.Product","op":"update","ids":["{{id}}"],"versions":["7"],"self":false}""", seen.Data);
        Assert.False(b.Reader.TryRead(out _));
        Assert.DoesNotContain(actor.UserId.ToString(), seen.Data);
    }

    [Fact]
    public void Hub_EnforcesLimits_AndDisposeFreesTheSlot()
    {
        var hub = Hub(perUser: 2, max: 3);
        var user = User(TenantA);
        var first = hub.TryAdd(user, Engine.For(user), out _)!;
        using var second = hub.TryAdd(user, Engine.For(user), out _)!;
        Assert.Null(hub.TryAdd(user, Engine.For(user), out var rejection));
        Assert.Equal(LiveRejection.UserLimit, rejection);
        using var third = hub.TryAdd(User(TenantB), Engine.For(user), out _)!;
        Assert.Null(hub.TryAdd(User(TenantB), Engine.For(user), out rejection));
        Assert.Equal(LiveRejection.NodeLimit, rejection);
        first.Dispose();
        first.Dispose(); // idempotent
        Assert.Equal(2, hub.Count);
        using var again = hub.TryAdd(user, Engine.For(user), out _);
        Assert.NotNull(again);
    }

    /// <summary>Security review http-3: under view-as the per-user limit counts against the administrator (not the viewed user id, which
    /// is <see cref="Guid.Empty"/> for every roles-only view-as) and <c>self</c> is never set (it would reveal the viewed user's changes).</summary>
    [Fact]
    public void Hub_ViewAs_CountsAgainstTheAdmin_AndNeverMarksSelf()
    {
        var hub = Hub(perUser: 1);
        var viewed = User(TenantA, Guid.Empty);
        Guid admin1 = Guid.CreateVersion7(), admin2 = Guid.CreateVersion7();
        using var first = hub.TryAdd(viewed, Engine.For(viewed), out _, viewAsAdmin: admin1)!;
        using var second = hub.TryAdd(viewed, Engine.For(viewed), out var rejection, viewAsAdmin: admin2);
        Assert.NotNull(second); // before the fix: UserLimit, shared by all admins viewing as roles only
        Assert.Null(hub.TryAdd(viewed, Engine.For(viewed), out rejection, viewAsAdmin: admin1));
        Assert.Equal(LiveRejection.UserLimit, rejection);

        var victim = User(TenantA);
        using var asVictim = hub.TryAdd(victim, Engine.For(victim), out _, viewAsAdmin: Guid.CreateVersion7())!;
        hub.Publish(Batch(TenantA, victim.UserId, Guid.CreateVersion7()));
        Assert.True(asVictim.Reader.TryRead(out var message));
        Assert.Contains("\"self\":false", message.Data);
    }

    [Fact]
    public void Hub_StalledReader_IsBounded_AndGetsOneReset()
    {
        var hub = Hub(capacity: 8);
        var user = User(TenantA);
        using var stalled = hub.TryAdd(user, Engine.For(user), out _)!;
        for (var i = 0; i < 1000; i++) hub.Publish(Batch(TenantA, Guid.Empty, Guid.CreateVersion7()));
        Assert.Equal(8, stalled.Reader.Count);
        Assert.True(stalled.TakeOverflow());
        Assert.Equal(0, stalled.Reader.Count);
        Assert.False(stalled.TakeOverflow());
        hub.Publish(Batch(TenantA, Guid.Empty, Guid.CreateVersion7()));
        Assert.Equal(1, stalled.Reader.Count); // delivering again after the reset
    }

    [Fact]
    public void Hub_FiltersPerPermissions()
    {
        var hub = Hub();
        var sales = User(TenantA, role: SampleRoles.Sales);
        using var s = hub.TryAdd(sales, Engine.For(sales), out _)!;
        var cost = new LiveGroup(Product.EntityId, LiveOp.Update, [Guid.CreateVersion7()], [1], [Product.Descriptor.FindMember("Cost")!.Index]);
        hub.Publish(new LiveBatch(TenantA, Guid.Empty, [cost]));
        Assert.False(s.Reader.TryRead(out _));
        hub.ResetAll("listener");
        Assert.True(s.Reader.TryRead(out var reset));
        Assert.Equal(("reset", """{"reason":"listener"}"""), (reset.Event, reset.Data));
    }

    private HttpClient Client(Guid user, Guid tenant, string role = SampleRoles.Manager, TimeSpan? lifetime = null, WebApplicationFactory<Program>? host = null)
    {
        var client = (host ?? api.Factory).CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", KeelDevTokens.Create(api.Auth, user, tenant, [role], lifetime: lifetime));
        return client;
    }

    private WebApplicationFactory<Program> Host(params (string Key, string Value)[] settings) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Testing");
            b.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(api.AppSettings)
                .AddInMemoryCollection(settings.ToDictionary(s => s.Key, s => (string?)s.Value)));
        });

    [Fact]
    public async Task Endpoint_StreamsHelloPingAndChanges_WithSseHeaders()
    {
        await using var host = Host(("Keel:Live:Transport", "local"), ("Keel:Live:HeartbeatSeconds", "1"));
        var tenant = Guid.CreateVersion7();
        var manager = Client(Guid.CreateVersion7(), tenant, host: host);
        await using var stream = await SseStream.OpenAsync(Client(Guid.CreateVersion7(), tenant, SampleRoles.Sales, host: host));
        Assert.Equal(HttpStatusCode.OK, stream.Response.StatusCode);
        Assert.Equal("text/event-stream", stream.Response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("no-cache", stream.Response.Headers.CacheControl?.ToString());
        Assert.Equal("no", stream.Response.Headers.GetValues("X-Accel-Buffering").Single());
        var hello = await stream.NextAsync();
        Assert.Equal("hello", hello?.Event);
        Assert.StartsWith("{\"heartbeat\":1,\"expiresAt\":\"", hello!.Data);
        Assert.Contains("retry: 3000", stream.Raw);
        Assert.Equal("ping", (await stream.NextAsync(TimeSpan.FromSeconds(5)))?.Event);

        var category = await (await manager.PostJson($"/api/data/{Category.EntityId}", """{"name":"Live"}""")).Json(HttpStatusCode.Created);
        var change = await stream.NextAsync("change");
        Assert.NotNull(change);
        Assert.Equal("1", change.Id);
        using var doc = JsonDocument.Parse(change.Data);
        Assert.Equal(["entity", "op", "ids", "versions", "self"], doc.RootElement.EnumerateObject().Select(p => p.Name));
        Assert.Equal((Category.EntityId, "create", false), (doc.RootElement.GetProperty("entity").GetString(), doc.RootElement.GetProperty("op").GetString(),
            doc.RootElement.GetProperty("self").GetBoolean()));
        Assert.Equal(category.GetProperty("Id").GetGuid(), doc.RootElement.GetProperty("ids")[0].GetGuid());
        Assert.Equal(category.GetProperty("$version").GetString(), doc.RootElement.GetProperty("versions")[0].GetString());

        // Meta announces the stream.
        var meta = await (await manager.GetAsync("/api/meta")).Json();
        Assert.True(meta.GetProperty("live").GetProperty("enabled").GetBoolean());
    }

    [Fact]
    public async Task Endpoint_Disabled_Is404_AndMetaSaysNothing()
    {
        await using var host = Host(("Keel:Live:Enabled", "false"));
        var client = Client(Guid.CreateVersion7(), Guid.CreateVersion7(), host: host);
        await (await client.GetAsync("/api/events")).Problem(HttpStatusCode.NotFound);
        var meta = await (await client.GetAsync("/api/meta")).Json();
        Assert.False(meta.TryGetProperty("live", out _));
    }

    [Fact]
    public async Task Endpoint_RequiresAToken_AndEndsWithReauthAtExpiry()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.Anonymous().GetAsync("/api/events")).StatusCode);
        var expired = api.Factory.CreateClient();
        expired.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            KeelDevTokens.Create(api.Auth, Guid.CreateVersion7(), Guid.CreateVersion7(), [SampleRoles.Manager], now: DateTimeOffset.UtcNow.AddHours(-3)));
        Assert.Equal(HttpStatusCode.Unauthorized, (await expired.GetAsync("/api/events")).StatusCode);

        await using var stream = await SseStream.OpenAsync(Client(Guid.CreateVersion7(), Guid.CreateVersion7(), lifetime: TimeSpan.FromSeconds(3)));
        Assert.Equal("hello", (await stream.NextAsync())?.Event);
        Assert.Equal("reauth", (await stream.NextAsync("reauth", TimeSpan.FromSeconds(10)))?.Event);
        Assert.True(await stream.EndedAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task Endpoint_SixthStreamOfAUser_Is429()
    {
        var user = Guid.CreateVersion7();
        var tenant = Guid.CreateVersion7();
        var streams = new List<SseStream>();
        try
        {
            for (var i = 0; i < 5; i++)
            {
                var s = await SseStream.OpenAsync(Client(user, tenant));
                streams.Add(s);
                Assert.Equal("hello", (await s.NextAsync())?.Event);
            }
            var rejected = await Client(user, tenant).GetAsync("/api/events");
            await rejected.Problem(HttpStatusCode.TooManyRequests);
            Assert.Equal("60", rejected.Headers.GetValues("Retry-After").Single());
        }
        finally
        {
            foreach (var s in streams) await s.DisposeAsync();
        }
        // Closed streams free their slots.
        for (var i = 0; i < 50 && api.Factory.Services.GetRequiredService<LiveHub>().Count > 0; i++) await Task.Delay(100);
        await using var again = await SseStream.OpenAsync(Client(user, tenant));
        Assert.Equal(HttpStatusCode.OK, again.Response.StatusCode);
    }
}
