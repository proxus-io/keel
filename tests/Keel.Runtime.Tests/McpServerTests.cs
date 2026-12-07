using System.Text;
using System.Text.Json;
using Keel.Mcp;

namespace Keel.Runtime.Tests;

/// <summary>The transport-neutral MCP core: JSON-RPC 2.0 framing, error codes, lifecycle, tools and resources dispatch.</summary>
public sealed class McpServerTests
{
    private sealed class FakeHandler : IMcpHandler
    {
        public McpServerInfo Info { get; } = new("fake", "Fake", "1.0", "Use the echo tool.");

        public ValueTask<IReadOnlyList<McpTool>> ListToolsAsync(CancellationToken cancellationToken) => new([
            new McpTool("echo", "Echo", "Echoes 'text'.", w =>
            {
                w.WriteStartObject();
                w.WriteString("type", "object");
                w.WriteEndObject();
            }, new McpToolAnnotations(ReadOnly: true, Destructive: false, Idempotent: true)),
        ]);

        public ValueTask<McpToolResult> CallToolAsync(string name, JsonElement arguments, CancellationToken cancellationToken) => name switch
        {
            "echo" => new(new McpToolResult(arguments.TryGetProperty("text", out var t) ? t.GetString()! : "")),
            "boom" => throw new InvalidOperationException("secret detail"),
            _ => throw new McpException(McpProtocol.InvalidParams, "Unknown tool: " + name),
        };

        public ValueTask<IReadOnlyList<McpResource>> ListResourcesAsync(CancellationToken cancellationToken) =>
            new([new McpResource("fake://a", "a", "A", "The A.", "text/plain")]);

        public ValueTask<IReadOnlyList<McpResourceTemplate>> ListResourceTemplatesAsync(CancellationToken cancellationToken) => new([]);

        public ValueTask<McpResourceContents?> ReadResourceAsync(string uri, CancellationToken cancellationToken) =>
            new(uri == "fake://a" ? new McpResourceContents(uri, "text/plain", "hello") : null);
    }

    private static async Task<JsonElement?> Send(string json)
    {
        var reply = await McpServer.HandleAsync(Encoding.UTF8.GetBytes(json), new FakeHandler(), TestContext.Current.CancellationToken);
        return reply.HasBody ? JsonDocument.Parse(reply.Json).RootElement.Clone() : null;
    }

    private static async Task<int> ErrorCode(string json) => (await Send(json))!.Value.GetProperty("error").GetProperty("code").GetInt32();

    [Fact]
    public async Task Initialize_NegotiatesTheVersion_AndAdvertisesToolsAndResources()
    {
        var r = (await Send("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"t","version":"1"}}}"""))!.Value;
        Assert.Equal(1, r.GetProperty("id").GetInt32());
        var result = r.GetProperty("result");
        Assert.Equal("2025-06-18", result.GetProperty("protocolVersion").GetString());
        Assert.False(result.GetProperty("capabilities").GetProperty("tools").GetProperty("listChanged").GetBoolean());
        Assert.True(result.GetProperty("capabilities").TryGetProperty("resources", out _));
        Assert.Equal("fake", result.GetProperty("serverInfo").GetProperty("name").GetString());
        Assert.Equal("Use the echo tool.", result.GetProperty("instructions").GetString());
        // An unknown revision is answered with the newest supported one (the client decides whether to continue).
        var other = (await Send("""{"jsonrpc":"2.0","id":"a","method":"initialize","params":{"protocolVersion":"1999-01-01"}}"""))!.Value;
        Assert.Equal(("a", McpProtocol.LatestVersion), (other.GetProperty("id").GetString(), other.GetProperty("result").GetProperty("protocolVersion").GetString()));
    }

    [Fact]
    public async Task Notifications_AndClientResponses_HaveNoReply()
    {
        Assert.Null(await Send("""{"jsonrpc":"2.0","method":"notifications/initialized"}"""));
        Assert.Null(await Send("""{"jsonrpc":"2.0","id":7,"result":{}}"""));
        Assert.Null(await Send("""[{"jsonrpc":"2.0","method":"notifications/initialized"}]"""));
    }

    [Theory]
    [InlineData("{not json", McpProtocol.ParseError)]
    [InlineData("""{"id":1,"method":"ping"}""", McpProtocol.InvalidRequest)]
    [InlineData("""{"jsonrpc":"1.0","id":1,"method":"ping"}""", McpProtocol.InvalidRequest)]
    [InlineData("""{"jsonrpc":"2.0","id":null,"method":"ping"}""", McpProtocol.InvalidRequest)]
    [InlineData("""{"jsonrpc":"2.0","id":{"x":1},"method":"ping"}""", McpProtocol.InvalidRequest)]
    [InlineData("""{"jsonrpc":"2.0","id":1.5,"method":"ping"}""", McpProtocol.InvalidRequest)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":5}""", McpProtocol.InvalidRequest)]
    [InlineData("""{"jsonrpc":"2.0","id":1}""", McpProtocol.InvalidRequest)]
    [InlineData("42", McpProtocol.InvalidRequest)]
    [InlineData("[]", McpProtocol.InvalidRequest)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"nope"}""", McpProtocol.MethodNotFound)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"ping","params":[1]}""", McpProtocol.InvalidParams)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}""", McpProtocol.InvalidParams)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{}}""", McpProtocol.InvalidParams)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"echo","arguments":[]}}""", McpProtocol.InvalidParams)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"missing"}}""", McpProtocol.InvalidParams)]
    [InlineData("""{"jsonrpc":"2.0","id":1,"method":"resources/read","params":{"uri":"fake://b"}}""", McpProtocol.ResourceNotFound)]
    public async Task MalformedOrUnknown_MapToJsonRpcErrorCodes(string json, int code) => Assert.Equal(code, await ErrorCode(json));

    [Fact]
    public async Task ParseErrors_HaveANullId_AndFailuresNeverLeakDetails()
    {
        Assert.Equal(JsonValueKind.Null, (await Send("{"))!.Value.GetProperty("id").ValueKind);
        var r = (await Send("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"boom"}}"""))!.Value;
        Assert.Equal(McpProtocol.InternalError, r.GetProperty("error").GetProperty("code").GetInt32());
        Assert.DoesNotContain("secret", r.GetRawText());
    }

    [Fact]
    public async Task Tools_AreListedWithAnnotations_AndCalled()
    {
        var list = (await Send("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}"""))!.Value.GetProperty("result").GetProperty("tools");
        var tool = Assert.Single(list.EnumerateArray());
        Assert.Equal("echo", tool.GetProperty("name").GetString());
        Assert.Equal("object", tool.GetProperty("inputSchema").GetProperty("type").GetString());
        Assert.True(tool.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean());
        Assert.False(tool.GetProperty("annotations").GetProperty("destructiveHint").GetBoolean());

        var call = (await Send("""{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"echo","arguments":{"text":"hi"}}}"""))!.Value
            .GetProperty("result");
        Assert.False(call.GetProperty("isError").GetBoolean());
        var content = Assert.Single(call.GetProperty("content").EnumerateArray());
        Assert.Equal(("text", "hi"), (content.GetProperty("type").GetString(), content.GetProperty("text").GetString()));
        // Absent arguments are an empty object.
        Assert.Equal("", (await Send("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"echo"}}"""))!.Value
            .GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task Resources_AreListedAndRead()
    {
        var list = (await Send("""{"jsonrpc":"2.0","id":1,"method":"resources/list"}"""))!.Value.GetProperty("result").GetProperty("resources");
        Assert.Equal("fake://a", Assert.Single(list.EnumerateArray()).GetProperty("uri").GetString());
        var read = (await Send("""{"jsonrpc":"2.0","id":2,"method":"resources/read","params":{"uri":"fake://a"}}"""))!.Value.GetProperty("result");
        Assert.Equal("hello", read.GetProperty("contents")[0].GetProperty("text").GetString());
        Assert.Empty((await Send("""{"jsonrpc":"2.0","id":3,"method":"resources/templates/list"}"""))!.Value.GetProperty("result")
            .GetProperty("resourceTemplates").EnumerateArray());
    }

    [Fact]
    public async Task Batches_AnswerEveryRequest_ButNeverInitialize()
    {
        var r = (await Send("""[{"jsonrpc":"2.0","id":1,"method":"ping"},{"jsonrpc":"2.0","method":"notifications/initialized"},{"jsonrpc":"2.0","id":2,"method":"nope"}]"""))!.Value;
        Assert.Equal(2, r.GetArrayLength());
        Assert.True(r[0].TryGetProperty("result", out _));
        Assert.Equal(McpProtocol.MethodNotFound, r[1].GetProperty("error").GetProperty("code").GetInt32());
        var init = (await Send("""[{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26"}}]"""))!.Value;
        Assert.Equal(McpProtocol.InvalidRequest, init[0].GetProperty("error").GetProperty("code").GetInt32());
    }
}
