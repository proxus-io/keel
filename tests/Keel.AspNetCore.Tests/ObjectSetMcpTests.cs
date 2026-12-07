using System.Net.Http.Headers;
using Keel.AspNetCore.Auth;
using Keel.Runtime.Ai;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Keel.AspNetCore.Tests;

/// <summary>
/// Object sets over MCP (<c>keel_object_sets</c>, <c>keel_object_set</c>, <c>keel_create_object_set</c> only with writes, <c>inSet</c> in
/// <c>keel_query</c>) and in the natural-language filter (the caller's visible sets are offered; only offered names are accepted).
/// </summary>
public sealed class ObjectSetMcpTests(ApiFixture api)
{
    private const string Cheap = """{"name":"Cheap","caption":"Cheap products","entity":"Inventory.Product","scope":"tenant","criteria":{"field":"Price","op":"lt","value":50}}""";

    [Fact]
    public async Task Tools_ListAndEvaluateSets_WithTheCallersPermissions()
    {
        var t = new Tenant(api);
        var rep = Guid.CreateVersion7();
        await t.ProductAsync("mine", rep, price: 5);
        await t.ProductAsync("theirs", Guid.CreateVersion7(), price: 6);
        await t.ProductAsync("dear", rep, price: 500);
        await (await t.As(Guid.CreateVersion7(), SampleRoles.Administrator).PostJson("/api/object-sets", Cheap)).Json(HttpStatusCode.Created);

        await using var host = McpClient.Host(api, allowWrites: false);
        var mcp = McpClient.For(api, host, t.ManagerId, t.Id, SampleRoles.Manager);
        var names = McpClient.Names(await mcp.Tools());
        Assert.Contains("keel_object_sets", names);
        Assert.Contains("keel_object_set", names);
        Assert.DoesNotContain("keel_create_object_set", names);

        var list = await mcp.Data("keel_object_sets", "{}");
        var set = Assert.Single(list.GetProperty("sets").EnumerateArray(), s => s.GetProperty("name").GetString() == "Cheap");
        Assert.Equal(Product.EntityId, set.GetProperty("entity").GetString());
        Assert.Equal("tenant", set.GetProperty("scope").GetString());
        Assert.False(list.GetProperty("truncated").GetBoolean());

        var rows = await mcp.Data("keel_object_set", """{"name":"Cheap","select":["Name"]}""");
        Assert.Equal(2, rows.GetProperty("rows").GetArrayLength());
        var query = await mcp.Data("keel_query", $$"""{"entity":"{{Product.EntityId}}","filter":{"inSet":"Cheap"},"select":["Name"]}""");
        Assert.Equal(2, query.GetProperty("rows").GetArrayLength());

        // A sales rep evaluates the same shared set with its own permissions: own products only.
        var repMcp = McpClient.For(api, host, rep, t.Id, SampleRoles.SalesRep);
        var repRows = await repMcp.Data("keel_object_set", """{"name":"Cheap","select":["Name"]}""");
        Assert.Equal(["mine"], repRows.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("Name").GetString()));
        Assert.Equal(404, (await repMcp.Error("keel_object_set", """{"name":"Nope"}""")).GetProperty("status").GetInt32());
        Assert.Equal(404, (await repMcp.Error("keel_object_set", """{"name":"no such/set"}""")).GetProperty("status").GetInt32());
    }

    [Fact]
    public async Task Create_IsListedOnlyWithWrites_AndKeepsTheSharingRule()
    {
        var t = new Tenant(api);
        await using var host = McpClient.Host(api, allowWrites: true);
        var mcp = McpClient.For(api, host, t.ManagerId, t.Id, SampleRoles.Manager);
        Assert.Contains("keel_create_object_set", McpClient.Names(await mcp.Tools()));
        await mcp.Data("keel_create_object_set", """{"name":"MyCheap","caption":"My cheap","entity":"Inventory.Product","criteria":{"field":"Price","op":"lt","value":5}}""");
        Assert.Contains((await mcp.Data("keel_object_sets", "{}")).GetProperty("sets").EnumerateArray(), s => s.GetProperty("name").GetString() == "MyCheap");
        // A manager cannot share with the organization (tenant-settings capability).
        Assert.Equal(403, (await mcp.Error("keel_create_object_set",
            """{"name":"Shared","caption":"Shared","entity":"Inventory.Product","scope":"tenant"}""")).GetProperty("status").GetInt32());
    }

    private sealed class FakeAi : IKeelAiClient
    {
        public Func<AiRequest, AiResponse> Respond { get; set; } = _ => throw new InvalidOperationException("no answer scripted");
        public List<AiRequest> Requests { get; } = [];

        public Task<AiResponse> CompleteAsync(AiRequest request, CancellationToken cancellationToken)
        {
            lock (Requests) Requests.Add(request);
            return Task.FromResult(Respond(request));
        }
    }

    private static AiResponse Answer(string sets) => new(AiStopReason.EndTurn,
        $$"""{"match":"all","conditions":[],"groups":[],"sets":{{sets}},"explanation":"In the set.","warnings":[]}""", new AiUsage(900, 40, 800, 0));

    [Fact]
    public async Task AiFilter_OffersTheCallersSets_AndAcceptsOnlyThose()
    {
        var fake = new FakeAi { Respond = _ => Answer("""["Cheap"]""") };
        await using var host = api.Factory.WithWebHostBuilder(b =>
        {
            b.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Keel:Ai:Enabled"] = "true",
                ["Keel:Ai:Provider"] = "test",
            }));
            b.ConfigureTestServices(s => s.AddSingleton<IKeelAiClient>(fake));
        });
        var t = new Tenant(api);
        await (await t.As(Guid.CreateVersion7(), SampleRoles.Administrator).PostJson("/api/object-sets", Cheap)).Json(HttpStatusCode.Created);
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", KeelDevTokens.Create(api.Auth, t.ManagerId, t.Id, [SampleRoles.Manager]));
        var body = JsonSerializer.Serialize(new Dictionary<string, string> { ["text"] = "products in the 'Cheap products' set" });

        var suggestion = await (await client.PostJson($"/api/ai/filter/{Product.EntityId}", body)).Json();
        Assert.Contains("""{"inSet":"Cheap"}""", suggestion.GetProperty("criteria").GetRawText());
        var prompt = Assert.Single(fake.Requests);
        Assert.Contains("<sets>", prompt.User);
        Assert.Contains("Cheap products", prompt.User);
        Assert.DoesNotContain("Cheap products", string.Concat(prompt.System.Select(b => b.Text))); // per caller, never in the cached prefix

        fake.Respond = _ => Answer("""["Secret"]""");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostJson($"/api/ai/filter/{Product.EntityId}", body)).StatusCode);
    }
}
