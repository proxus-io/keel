using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using Keel.AspNetCore.Auth;
using Keel.Events;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace Keel.AspNetCore.Tests;

/// <summary>
/// The outbox dispatcher in the real host: events committed with a change are delivered to registered handlers (tenant, user and
/// payload intact), a failing handler is retried and dead-lettered without affecting the others, and without
/// <c>ConnectionStrings:KeelDispatcher</c> the dispatcher stays off (events wait in <c>keel.outbox</c>).
/// </summary>
[Collection(OutboxCollection.Name)]
public sealed class OutboxDispatcherTests(ApiFixture api)
{
    private sealed class Recorder : IKeelEventHandler
    {
        public ConcurrentQueue<(KeelEvent Event, Guid Tenant)> Seen { get; } = new();
        public string Name => "test.recorder";
        public IReadOnlyCollection<string> Topics => [KeelTopics.EntityChangedOf(Category.EntityId)];
        public async ValueTask HandleAsync(KeelEvent e, KeelEventContext context, CancellationToken cancellationToken)
        {
            // A system session in the event's tenant can read what the event points at (the change is committed).
            await using var session = context.CreateSystemSession("test recorder");
            Assert.NotNull(await session.GetAsync<Category>(e.AsEntityChanged().Ids[0], cancellationToken: cancellationToken));
            Seen.Enqueue((e, context.TenantId));
        }
    }

    private sealed class Failing : IKeelEventHandler
    {
        public string Name => "test.failing";
        public IReadOnlyCollection<string> Topics => [KeelTopics.EntityChanged];
        public ValueTask HandleAsync(KeelEvent e, KeelEventContext context, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("handler is broken");
    }

    private async Task<string> AdminScalar(string sql)
    {
        await using var connection = new NpgsqlConnection(api.AdminConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToString(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture) ?? "";
    }

    private static async Task Until(Func<Task<bool>> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!await condition())
        {
            if (DateTime.UtcNow > deadline) Assert.Fail("Timed out waiting for " + what);
            await Task.Delay(100);
        }
    }

    [Fact]
    public async Task Events_AreDelivered_AndFailingHandlers_AreDeadLettered()
    {
        var recorder = new Recorder();
        await using var host = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Testing");
            b.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(api.AppSettings).AddInMemoryCollection(new Dictionary<string, string?>
            {
                [KeelOptions.DispatcherConnectionStringKey] = api.DispatcherConnectionString,
                ["Keel:Outbox:PollMilliseconds"] = "50",
                ["Keel:Outbox:MaxAttempts"] = "2",
            }));
            b.ConfigureTestServices(s => s.AddKeelEventHandler(_ => recorder).AddKeelEventHandler(_ => new Failing()));
        });
        var tenant = Guid.CreateVersion7();
        var user = Guid.CreateVersion7();
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", KeelDevTokens.Create(api.Auth, user, tenant, [SampleRoles.Manager]));
        var created = await client.PostAsync($"/api/data/{Category.EntityId}", new StringContent("""{"name":"Outboxed"}""", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = JsonDocument.Parse(await created.Content.ReadAsStringAsync()).RootElement.GetProperty("Id").GetGuid();

        await Until(() => Task.FromResult(!recorder.Seen.IsEmpty), "the recorder");
        var (e, t) = Assert.Single(recorder.Seen);
        Assert.Equal((tenant, tenant, user, KeelTopics.EntityChanged, 1), (t, e.TenantId, e.UserId, e.Topic, e.Attempt));
        Assert.Equal((Category.EntityId, "create", id), (e.AsEntityChanged().EntityId, e.AsEntityChanged().Op, e.AsEntityChanged().Ids.Single()));
        Assert.Equal("0", await AdminScalar($"SELECT count(*) FROM keel.outbox WHERE tenant_id = '{tenant}' AND consumer = 'test.recorder'"));

        await Until(async () => await AdminScalar($"SELECT count(*) FROM keel.outbox WHERE tenant_id = '{tenant}' AND consumer = 'test.failing' AND dead") == "1",
            "the failing handler's row to be dead-lettered");
        Assert.Equal("2|InvalidOperationException: handler is broken", await AdminScalar(
            $"SELECT attempts || '|' || last_error FROM keel.outbox WHERE tenant_id = '{tenant}' AND consumer = 'test.failing'"));
    }

    [Fact]
    public async Task WithoutDispatcherConnection_EventsWaitInTheOutbox()
    {
        var tenant = Guid.CreateVersion7();
        var client = api.Client(Guid.CreateVersion7(), tenant, SampleRoles.Manager);
        async Task<Guid> Create(string entity, string body)
        {
            var response = await client.PostAsync($"/api/data/{entity}", new StringContent(body, Encoding.UTF8, "application/json"));
            Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
            return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("Id").GetGuid();
        }
        var product = await Create(Product.EntityId, $$"""{"name":"P","sku":"p-{{tenant:N}}","price":5,"cost":1,"stock":3,"ownerId":"{{Guid.CreateVersion7()}}"}""");
        var warehouse = await Create(Warehouse.EntityId, """{"name":"W","code":"W1"}""");
        await Create(StockMovement.EntityId, $$"""{"productId":"{{product}}","warehouseId":"{{warehouse}}","quantity":-1}""");
        await Task.Delay(300);
        // Sample.LowStock (registered by the host) has its row, undelivered.
        Assert.Equal("1|0", await AdminScalar($"SELECT count(*) || '|' || max(attempts) FROM keel.outbox WHERE tenant_id = '{tenant}' AND consumer = 'Sample.LowStock'"));
    }
}

/// <summary>Tests that start a host with the outbox dispatcher run one at a time (a dispatcher delivers every tenant's rows).</summary>
public static class OutboxCollection
{
    public const string Name = "Outbox dispatcher";
}
