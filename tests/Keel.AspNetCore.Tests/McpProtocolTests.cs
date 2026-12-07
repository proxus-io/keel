namespace Keel.AspNetCore.Tests;

/// <summary>
/// <c>/mcp</c> over HTTP: off by default, bearer authentication like the REST API, Streamable HTTP rules (POST only, Origin check,
/// protocol version header, Accept / Content-Type negotiation, 202 for notifications), JSON-RPC error codes and the rate limit.
/// </summary>
public sealed class McpProtocolTests(ApiFixture api)
{
    private const string Ping = """{"jsonrpc":"2.0","id":1,"method":"ping"}""";

    [Fact]
    public async Task Disabled_ByDefault_IsNotMapped()
    {
        var client = api.Client(Guid.CreateVersion7(), Guid.CreateVersion7(), SampleRoles.Manager);
        Assert.Equal(HttpStatusCode.NotFound, (await new McpClient(client).Post(Ping)).StatusCode);
    }

    [Fact]
    public async Task Lifecycle_Initialize_Initialized_Ping_ToolsList()
    {
        await using var host = McpClient.Host(api);
        var mcp = McpClient.For(api, host, Guid.CreateVersion7(), Guid.CreateVersion7(), SampleRoles.Manager);
        var init = await mcp.Result("initialize", """{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"tests","version":"1"}}""");
        Assert.Equal("2025-06-18", init.GetProperty("protocolVersion").GetString());
        Assert.Equal("keel", init.GetProperty("serverInfo").GetProperty("name").GetString());
        Assert.Contains("untrusted", init.GetProperty("instructions").GetString());
        Assert.True(init.GetProperty("capabilities").TryGetProperty("tools", out _));

        var initialized = await mcp.Post("""{"jsonrpc":"2.0","method":"notifications/initialized"}""",
            r => r.Headers.Add("MCP-Protocol-Version", "2025-06-18"));
        Assert.Equal(HttpStatusCode.Accepted, initialized.StatusCode);
        Assert.Empty(await initialized.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        Assert.Equal(JsonValueKind.Object, (await mcp.Result("ping")).ValueKind);
        var names = McpClient.Names(await mcp.Tools());
        Assert.Equal(["keel_describe", "keel_query", "keel_aggregate", "keel_get", "keel_neighbors", "keel_expand", "keel_path", "keel_object_sets", "keel_object_set", "keel_create_object_set", "keel_create", "keel_update", "keel_delete", "keel_run_action", "keel_trend", "keel_timeseries", "keel_calendar", "keel_schedules", "keel_dashboards"], names);
        var tools = await mcp.Tools();
        var delete = tools.EnumerateArray().Single(t => t.GetProperty("name").GetString() == "keel_delete").GetProperty("annotations");
        Assert.Equal((false, true, true), (delete.GetProperty("readOnlyHint").GetBoolean(), delete.GetProperty("destructiveHint").GetBoolean(),
            delete.GetProperty("idempotentHint").GetBoolean()));
        var query = tools.EnumerateArray().Single(t => t.GetProperty("name").GetString() == "keel_query");
        Assert.True(query.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean());
        Assert.Contains("untrusted", query.GetProperty("description").GetString());
        Assert.False(query.GetProperty("inputSchema").GetProperty("additionalProperties").GetBoolean());
    }

    [Fact]
    public async Task Transport_Rules()
    {
        await using var host = McpClient.Host(api);
        var mcp = McpClient.For(api, host, Guid.CreateVersion7(), Guid.CreateVersion7(), SampleRoles.Viewer);

        // Same bearer authentication as the REST API.
        var anonymous = host.CreateClient();
        var unauthorized = await new McpClient(anonymous).Post(Ping);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);

        var get = await mcp.Http.GetAsync("/mcp", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, get.StatusCode);
        Assert.Contains("POST", get.Content.Headers.Allow);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await mcp.Http.DeleteAsync("/mcp", TestContext.Current.CancellationToken)).StatusCode);

        // DNS-rebinding protection: foreign browser origins are refused, the server's own origin and origin-less clients pass.
        Assert.Equal(HttpStatusCode.Forbidden, (await mcp.Post(Ping, r => r.Headers.Add("Origin", "http://evil.example"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await mcp.Post(Ping, r => r.Headers.Add("Origin", "null"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await mcp.Post(Ping, r => r.Headers.Add("Origin", "http://localhost"))).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await mcp.Post(Ping, r => r.Headers.Add("MCP-Protocol-Version", "1999-01-01"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotAcceptable, (await mcp.Post(Ping, r =>
        {
            r.Headers.Accept.Clear();
            r.Headers.Accept.ParseAdd("text/html");
        })).StatusCode);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await mcp.Post(Ping, r =>
            r.Content = new StringContent(Ping, System.Text.Encoding.UTF8, "text/plain"))).StatusCode);

        // A client that accepts only SSE gets the response as one "message" event.
        var sse = await mcp.Post(Ping, r =>
        {
            r.Headers.Accept.Clear();
            r.Headers.Accept.ParseAdd("text/event-stream");
        });
        Assert.Equal("text/event-stream", sse.Content.Headers.ContentType?.MediaType);
        var text = await sse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.StartsWith("event: message\ndata: {", text);
        Assert.EndsWith("}\n\n", text);
    }

    [Theory]
    [InlineData("{oops", -32700)]
    [InlineData("""{"jsonrpc":"2.0","id":1}""", -32600)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"prompts/list"}""", -32601)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"keel_drop_database"}}""", -32602)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"resources/read","params":{"uri":"keel://entity/Telemetry.SensorReading"}}""", -32002)]
    public async Task MalformedJsonRpc_MapsToErrorCodes(string json, int code)
    {
        await using var host = McpClient.Host(api);
        var mcp = McpClient.For(api, host, Guid.CreateVersion7(), Guid.CreateVersion7(), SampleRoles.Viewer);
        var response = await (await mcp.Post(json)).Json();
        Assert.Equal(code, response.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task RateLimit_PerUser_Answers429WithRetryAfter()
    {
        await using var host = McpClient.Host(api, settings: new() { ["Keel:Mcp:RateLimit:PermitsPerMinute"] = "1", ["Keel:Mcp:RateLimit:Burst"] = "2" });
        var tenant = Guid.CreateVersion7();
        var mcp = McpClient.For(api, host, Guid.CreateVersion7(), tenant, SampleRoles.Viewer);
        Assert.Equal(HttpStatusCode.OK, (await mcp.Post(Ping)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await mcp.Post(Ping)).StatusCode);
        var limited = await mcp.Post(Ping);
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.True(limited.Headers.RetryAfter?.Delta?.TotalSeconds > 0);
        // Another user of the same tenant has its own bucket.
        Assert.Equal(HttpStatusCode.OK, (await McpClient.For(api, host, Guid.CreateVersion7(), tenant, SampleRoles.Viewer).Post(Ping)).StatusCode);
    }

    [Fact]
    public async Task Resources_DescribeTheModel_TrimmedPerCaller()
    {
        await using var host = McpClient.Host(api);
        var mcp = McpClient.For(api, host, Guid.CreateVersion7(), Guid.CreateVersion7(), SampleRoles.Viewer);
        var list = await mcp.Result("resources/list");
        Assert.Equal("keel://model", Assert.Single(list.GetProperty("resources").EnumerateArray()).GetProperty("uri").GetString());
        var model = await mcp.Result("resources/read", """{"uri":"keel://model"}""");
        var ids = JsonDocument.Parse(model.GetProperty("contents")[0].GetProperty("text").GetString()!).RootElement.GetProperty("entities")
            .EnumerateArray().Select(e => e.GetProperty("id").GetString()).ToList();
        Assert.Contains(Product.EntityId, ids);
        Assert.DoesNotContain(SensorReading.EntityId, ids);
        var entity = await mcp.Result("resources/read", $$"""{"uri":"keel://entity/{{Product.EntityId}}"}""");
        Assert.Contains("\"Price\"", entity.GetProperty("contents")[0].GetProperty("text").GetString());
    }
}
