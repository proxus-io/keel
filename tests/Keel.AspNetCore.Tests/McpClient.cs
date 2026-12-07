using System.Net.Http.Headers;
using System.Text;
using Keel.AspNetCore.Auth;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace Keel.AspNetCore.Tests;

/// <summary>A JSON-RPC client of <c>/mcp</c> for tests (one bearer token per client).</summary>
public sealed class McpClient(HttpClient http)
{
    private int _id;

    public HttpClient Http => http;

    /// <summary>The fixture's host with MCP on (writes as given) plus <paramref name="settings"/>; dispose it.</summary>
    public static WebApplicationFactory<Program> Host(ApiFixture api, bool allowWrites = true, Dictionary<string, string?>? settings = null) =>
        api.Factory.WithWebHostBuilder(b => b.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Keel:Mcp:Enabled"] = "true",
            ["Keel:Mcp:AllowWrites"] = allowWrites ? "true" : "false",
        }).AddInMemoryCollection(settings ?? [])));

    public static McpClient For(ApiFixture api, WebApplicationFactory<Program> host, Guid user, Guid tenant, params string[] roles)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", KeelDevTokens.Create(api.Auth, user, tenant, roles));
        return new McpClient(client);
    }

    public Task<HttpResponseMessage> Post(string json, Action<HttpRequestMessage>? configure = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");
        configure?.Invoke(request);
        return http.SendAsync(request);
    }

    /// <summary>The whole JSON-RPC response of <paramref name="method"/> (HTTP 200 asserted).</summary>
    public async Task<JsonElement> Rpc(string method, string? parameters = null)
    {
        var id = Interlocked.Increment(ref _id);
        var json = $$"""{"jsonrpc":"2.0","id":{{id}},"method":"{{method}}"{{(parameters is null ? "" : ",\"params\":" + parameters)}}}""";
        var response = await (await Post(json)).Json();
        Assert.Equal(id, response.GetProperty("id").GetInt32());
        return response;
    }

    public async Task<JsonElement> Result(string method, string? parameters = null) => (await Rpc(method, parameters)).GetProperty("result");

    public async Task<JsonElement> Tools() => (await Result("tools/list")).GetProperty("tools");

    /// <summary>Calls a tool: (isError, the parsed text content — <c>{"untrusted":true,"data"|"error":..}</c>).</summary>
    public async Task<(bool IsError, JsonElement Content)> Call(string tool, string arguments)
    {
        var result = await Result("tools/call", $$"""{"name":"{{tool}}","arguments":{{arguments}}}""");
        var text = Assert.Single(result.GetProperty("content").EnumerateArray()).GetProperty("text").GetString()!;
        var content = JsonDocument.Parse(text).RootElement.Clone();
        Assert.True(content.GetProperty("untrusted").GetBoolean());
        return (result.GetProperty("isError").GetBoolean(), content);
    }

    /// <summary>A successful call's <c>data</c>.</summary>
    public async Task<JsonElement> Data(string tool, string arguments)
    {
        var (isError, content) = await Call(tool, arguments);
        Assert.False(isError, content.GetRawText());
        return content.GetProperty("data");
    }

    /// <summary>A failed call's <c>error</c> (problem details without type / title).</summary>
    public async Task<JsonElement> Error(string tool, string arguments)
    {
        var (isError, content) = await Call(tool, arguments);
        Assert.True(isError, content.GetRawText());
        return content.GetProperty("error");
    }

    public static IReadOnlyList<string> Names(JsonElement tools) => [.. tools.EnumerateArray().Select(t => t.GetProperty("name").GetString()!)];

    /// <summary>The <c>enum</c> of a tool's input property (entity or action ids).</summary>
    public static IReadOnlyList<string> Enum(JsonElement tools, string tool, string property) =>
        [.. tools.EnumerateArray().Single(t => t.GetProperty("name").GetString() == tool).GetProperty("inputSchema").GetProperty("properties")
            .GetProperty(property).GetProperty("enum").EnumerateArray().Select(v => v.GetString()!)];
}
