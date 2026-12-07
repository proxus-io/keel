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
/// <c>POST /api/ai/filter/{entityId}</c> against the real host with a fake <see cref="IKeelAiClient"/> (no network): off by default, the
/// prompt trimmed to the caller, the answer validated with the caller's permissions (a hidden member is a 422, the filter works in a query
/// and stays tenant-scoped), refusal / truncation / provider errors as friendly problems, rate limit and input limits.
/// </summary>
public sealed class AiFilterEndpointTests(ApiFixture api)
{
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

    private static AiResponse Answer(string conditions) => new(AiStopReason.EndTurn,
        $$"""{"match":"all","conditions":{{conditions}},"groups":[],"explanation":"Products costing more than 100.","warnings":["Ignored the colour."]}""",
        new AiUsage(900, 40, 800, 0));

    private const string CostAbove100 = """[{"field":"Cost","op":"gt","value":100,"valueTo":null,"values":[]}]""";

    private WebApplicationFactory<Program> Host(FakeAi fake, Dictionary<string, string?>? settings = null) =>
        api.Factory.WithWebHostBuilder(b =>
        {
            b.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Keel:Ai:Enabled"] = "true",
                ["Keel:Ai:Provider"] = "test",
            }).AddInMemoryCollection(settings ?? []));
            b.ConfigureTestServices(s => s.AddSingleton<IKeelAiClient>(fake));
        });

    private HttpClient Client(WebApplicationFactory<Program> host, Guid user, Guid tenant, params string[] roles)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", KeelDevTokens.Create(api.Auth, user, tenant, roles));
        return client;
    }

    private static Task<HttpResponseMessage> Ask(HttpClient client, string entityId, string text = "products that cost more than 100") =>
        client.PostJson($"/api/ai/filter/{entityId}", JsonSerializer.Serialize(new Dictionary<string, string> { ["text"] = text }));

    private static async Task<string?> Code(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"Expected {(int)expected}, got {(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.TryGetProperty("code", out var c) ? c.GetString() : null;
    }

    [Fact]
    public async Task IsOff_ByDefault()
    {
        var t = new Tenant(api);
        await (await Ask(t.Manager, Product.EntityId)).Problem(HttpStatusCode.NotFound);
        Assert.False((await (await t.Manager.GetAsync("/api/meta")).Json()).TryGetProperty("ai", out _));
    }

    [Fact]
    public async Task Suggestion_IsValidatedForTheCaller_AndWorksAsAQueryFilter()
    {
        var fake = new FakeAi { Respond = _ => Answer(CostAbove100) };
        await using var host = Host(fake);
        var t = new Tenant(api);
        await t.ProductAsync("Cheap", t.ManagerId, price: 50, cost: 20);
        await t.ProductAsync("Pricey", t.ManagerId, price: 500, cost: 200);
        var manager = Client(host, t.ManagerId, t.Id, SampleRoles.Manager);
        Assert.True((await (await manager.GetAsync("/api/meta")).Json()).GetProperty("ai").GetProperty("filter").GetBoolean());

        var suggestion = await (await Ask(manager, Product.EntityId)).Json();
        Assert.Equal("""{"and":[{"field":"Cost","op":"gt","value":100}]}""", suggestion.GetProperty("criteria").GetRawText());
        Assert.Equal("Products costing more than 100.", suggestion.GetProperty("explanation").GetString());
        Assert.Equal(["Ignored the colour."], suggestion.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()));
        var managerPrompt = Assert.Single(fake.Requests);
        Assert.Contains("\"Cost\"", managerPrompt.System[1].Text);
        Assert.Contains("products that cost more than 100", managerPrompt.User);
        Assert.DoesNotContain("products that cost", string.Concat(managerPrompt.System.Select(b => b.Text)));

        var query = $$"""{"filter":{{suggestion.GetProperty("criteria").GetRawText()}},"select":["Name"]}""";
        var rows = (await (await manager.PostJson($"/api/data/{Product.EntityId}/query", query)).Json()).GetProperty("rows");
        Assert.Equal(["Pricey"], rows.EnumerateArray().Select(r => r.GetProperty("Name").GetString()));
        // The same criteria in another tenant: RLS scopes it, nothing of tenant t is visible.
        var other = new Tenant(api);
        Assert.Empty((await (await Client(host, other.ManagerId, other.Id, SampleRoles.Manager).PostJson($"/api/data/{Product.EntityId}/query", query)).Json())
            .GetProperty("rows").EnumerateArray());
    }

    [Fact]
    public async Task HiddenMembers_AreNeverDescribed_AndRejectedWhenSuggested()
    {
        var fake = new FakeAi { Respond = _ => Answer(CostAbove100) }; // e.g. "filter by cost" typed by a viewer
        await using var host = Host(fake);
        var t = new Tenant(api);
        var viewer = Client(host, Guid.CreateVersion7(), t.Id, SampleRoles.Viewer);
        Assert.Equal("ai.invalid", await Code(await Ask(viewer, Product.EntityId), HttpStatusCode.UnprocessableEntity));
        var prompt = Assert.Single(fake.Requests);
        Assert.DoesNotContain("\"Cost\"", prompt.System[1].Text);
        Assert.Contains("\"Price\"", prompt.System[1].Text);
        // Entity the viewer cannot read: 403 before any model call.
        await (await Ask(viewer, SensorReading.EntityId)).Problem(HttpStatusCode.Forbidden);
        Assert.Single(fake.Requests);
        await (await Ask(viewer, "Nope.Entity")).Problem(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ModelAndProviderFailures_AreFriendlyProblems()
    {
        var fake = new FakeAi();
        await using var host = Host(fake, new() { ["Keel:Ai:RateLimit:PermitsPerMinute"] = "0" });
        var t = new Tenant(api);
        var manager = Client(host, t.ManagerId, t.Id, SampleRoles.Manager);
        fake.Respond = _ => new AiResponse(AiStopReason.Refusal, null, default);
        Assert.Equal("ai.refused", await Code(await Ask(manager, Product.EntityId), HttpStatusCode.UnprocessableEntity));
        fake.Respond = _ => new AiResponse(AiStopReason.MaxTokens, null, default);
        Assert.Equal("ai.tooComplex", await Code(await Ask(manager, Product.EntityId), HttpStatusCode.UnprocessableEntity));
        fake.Respond = _ => Answer("[]");
        Assert.Equal("ai.noFilter", await Code(await Ask(manager, Product.EntityId), HttpStatusCode.UnprocessableEntity));
        fake.Respond = _ => throw KeelAiException.Busy(9);
        var busy = await Ask(manager, Product.EntityId);
        Assert.Equal("ai.busy", await Code(busy, HttpStatusCode.ServiceUnavailable));
        Assert.Equal(TimeSpan.FromSeconds(9), busy.Headers.RetryAfter?.Delta);
        fake.Respond = _ => throw KeelAiException.Timeout();
        Assert.Equal("ai.timeout", await Code(await Ask(manager, Product.EntityId), HttpStatusCode.ServiceUnavailable));

        // Input limits and localized messages; nothing reaches the model.
        var count = fake.Requests.Count;
        Assert.Equal("ai.textTooLong", await Code(await Ask(manager, Product.EntityId, new string('a', 501)), HttpStatusCode.BadRequest));
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/ai/filter/{Product.EntityId}")
        {
            Content = new StringContent("""{"text":"  "}""", System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("X-Keel-Locale", "tr");
        Assert.Equal("Filtreyi birkaç kelimeyle tarif edin.", await (await manager.SendAsync(request)).Problem(HttpStatusCode.BadRequest));
        await (await manager.PostJson($"/api/ai/filter/{Product.EntityId}", """{"text":"x","prompt":"y"}""")).Problem(HttpStatusCode.BadRequest);
        Assert.Equal(count, fake.Requests.Count);
    }

    [Fact]
    public async Task RateLimit_IsPerUser()
    {
        var fake = new FakeAi { Respond = _ => Answer(CostAbove100) };
        await using var host = Host(fake, new() { ["Keel:Ai:RateLimit:PermitsPerMinute"] = "1", ["Keel:Ai:RateLimit:Burst"] = "1" });
        var t = new Tenant(api);
        var manager = Client(host, t.ManagerId, t.Id, SampleRoles.Manager);
        await (await Ask(manager, Product.EntityId)).Json();
        var limited = await Ask(manager, Product.EntityId);
        Assert.Equal("ai.rateLimited", await Code(limited, HttpStatusCode.TooManyRequests));
        Assert.NotNull(limited.Headers.RetryAfter);
        await (await Ask(Client(host, Guid.CreateVersion7(), t.Id, SampleRoles.Manager), Product.EntityId)).Json();
    }
}
