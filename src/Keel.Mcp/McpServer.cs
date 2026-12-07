using System.Buffers;
using System.Text.Json;

namespace Keel.Mcp;

/// <summary>
/// The answer to one HTTP message: <see cref="Json"/> (a JSON-RPC response object, or an array for a batch) or nothing
/// (<see cref="HasBody"/> false: only notifications or client responses were received ⇒ HTTP 202).
/// </summary>
public sealed record McpReply(byte[]? Json)
{
    public bool HasBody => Json is not null;
}

/// <summary>
/// Transport-neutral MCP server: parses one POSTed JSON-RPC message (or a batch, for 2025-03-26 clients), dispatches requests to an
/// <see cref="IMcpHandler"/> and writes the responses. Stateless: no session id; every request carries its own authentication, so tools
/// are listed and called with the caller's current permissions.
/// <list type="bullet">
/// <item>Malformed JSON ⇒ <c>-32700</c> (id null); not a JSON-RPC 2.0 message, null or non-scalar id ⇒ <c>-32600</c>.</item>
/// <item>Unknown method ⇒ <c>-32601</c>; missing / wrongly typed params ⇒ <c>-32602</c>; handler failures other than
/// <see cref="McpException"/> ⇒ <c>-32603</c> with a generic message (never exception details).</item>
/// <item>Notifications (no id) and client responses are accepted without a reply.</item>
/// </list>
/// </summary>
public static class McpServer
{
    /// <summary>Most messages of one batch.</summary>
    public const int MaxBatch = 32;

    private static readonly JsonDocumentOptions DocumentOptions = new() { MaxDepth = 64 };

    public static async ValueTask<McpReply> HandleAsync(ReadOnlyMemory<byte> body, IMcpHandler handler, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(handler);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body, DocumentOptions);
        }
        catch (JsonException)
        {
            return new McpReply(Write(w => WriteError(w, default, McpProtocol.ParseError, "Parse error: the body is not valid JSON.")));
        }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Array)
            {
                var single = await ProcessAsync(root, handler, cancellationToken);
                return new McpReply(single);
            }
            var count = root.GetArrayLength();
            if (count is 0 or > MaxBatch)
                return new McpReply(Write(w => WriteError(w, default, McpProtocol.InvalidRequest,
                    count == 0 ? "Invalid request: empty batch." : $"Invalid request: a batch holds at most {MaxBatch} messages.")));
            var responses = new List<byte[]>();
            foreach (var message in root.EnumerateArray())
            {
                if (message.ValueKind == JsonValueKind.Object && message.TryGetProperty("method", out var m)
                    && m.ValueKind == JsonValueKind.String && m.ValueEquals(McpProtocol.Methods.Initialize))
                {
                    responses.Add(Write(w => WriteError(w, Id(message), McpProtocol.InvalidRequest, "Invalid request: initialize cannot be batched.")));
                    continue;
                }
                if (await ProcessAsync(message, handler, cancellationToken) is { } response) responses.Add(response);
            }
            if (responses.Count == 0) return new McpReply(null);
            return new McpReply(Write(w =>
            {
                w.WriteStartArray();
                foreach (var r in responses) w.WriteRawValue(r, skipInputValidation: true);
                w.WriteEndArray();
            }));
        }
    }

    /// <summary>One message ⇒ its response bytes, or null for notifications and client responses.</summary>
    private static async ValueTask<byte[]?> ProcessAsync(JsonElement message, IMcpHandler handler, CancellationToken cancellationToken)
    {
        if (message.ValueKind != JsonValueKind.Object)
            return Write(w => WriteError(w, default, McpProtocol.InvalidRequest, "Invalid request: expected a JSON-RPC object."));
        var hasId = message.TryGetProperty("id", out var id);
        if (hasId && id.ValueKind is not (JsonValueKind.String or JsonValueKind.Number))
            return Write(w => WriteError(w, default, McpProtocol.InvalidRequest, "Invalid request: 'id' must be a string or a number."));
        if (hasId && id.ValueKind == JsonValueKind.Number && !id.TryGetInt64(out _))
            return Write(w => WriteError(w, default, McpProtocol.InvalidRequest, "Invalid request: a numeric 'id' must be an integer."));
        if (!message.TryGetProperty("jsonrpc", out var version) || version.ValueKind != JsonValueKind.String || !version.ValueEquals("2.0"))
            return Write(w => WriteError(w, hasId ? id : default, McpProtocol.InvalidRequest, "Invalid request: 'jsonrpc' must be \"2.0\"."));
        if (!message.TryGetProperty("method", out var methodElement))
        {
            // A response to a server request (we send none) — accepted and ignored, like any notification.
            if (message.TryGetProperty("result", out _) || message.TryGetProperty("error", out _)) return null;
            return Write(w => WriteError(w, hasId ? id : default, McpProtocol.InvalidRequest, "Invalid request: 'method' is missing."));
        }
        if (methodElement.ValueKind != JsonValueKind.String)
            return Write(w => WriteError(w, hasId ? id : default, McpProtocol.InvalidRequest, "Invalid request: 'method' must be a string."));
        if (!hasId) return null; // notification (notifications/initialized, notifications/cancelled, ...): nothing to answer
        var hasParams = message.TryGetProperty("params", out var parameters);
        if (hasParams && parameters.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null))
            return Write(w => WriteError(w, id, McpProtocol.InvalidParams, "Invalid params: 'params' must be an object."));
        if (!hasParams || parameters.ValueKind == JsonValueKind.Null) parameters = default;
        var method = methodElement.GetString()!;
        try
        {
            return await DispatchAsync(id, method, parameters, handler, cancellationToken);
        }
        catch (McpException ex)
        {
            return Write(w => WriteError(w, id, ex.Code, ex.Message));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Write(w => WriteError(w, id, McpProtocol.InternalError, "Internal error."));
        }
    }

    private static async ValueTask<byte[]> DispatchAsync(JsonElement id, string method, JsonElement parameters, IMcpHandler handler,
        CancellationToken cancellationToken)
    {
        switch (method)
        {
            case McpProtocol.Methods.Initialize:
            {
                var requested = String(parameters, "protocolVersion", required: true)!;
                var version = McpProtocol.IsSupported(requested) ? requested : McpProtocol.LatestVersion;
                var info = handler.Info;
                return Result(id, w =>
                {
                    w.WriteString("protocolVersion", version);
                    w.WriteStartObject("capabilities");
                    w.WriteStartObject("tools");
                    w.WriteBoolean("listChanged", false);
                    w.WriteEndObject();
                    w.WriteStartObject("resources");
                    w.WriteBoolean("subscribe", false);
                    w.WriteBoolean("listChanged", false);
                    w.WriteEndObject();
                    w.WriteEndObject();
                    w.WriteStartObject("serverInfo");
                    w.WriteString("name", info.Name);
                    w.WriteString("title", info.Title);
                    w.WriteString("version", info.Version);
                    w.WriteEndObject();
                    if (info.Instructions is { } instructions) w.WriteString("instructions", instructions);
                });
            }
            case McpProtocol.Methods.Ping:
                return Result(id, static _ => { });
            case McpProtocol.Methods.ToolsList:
            {
                var tools = await handler.ListToolsAsync(cancellationToken);
                return Result(id, w =>
                {
                    w.WriteStartArray("tools");
                    foreach (var tool in tools) WriteTool(w, tool);
                    w.WriteEndArray();
                });
            }
            case McpProtocol.Methods.ToolsCall:
            {
                var name = String(parameters, "name", required: true)!;
                JsonElement arguments;
                if (parameters.TryGetProperty("arguments", out var args) && args.ValueKind != JsonValueKind.Null)
                {
                    if (args.ValueKind != JsonValueKind.Object) throw new McpException(McpProtocol.InvalidParams, "Invalid params: 'arguments' must be an object.");
                    arguments = args;
                }
                else
                {
                    arguments = EmptyObject.RootElement;
                }
                var result = await handler.CallToolAsync(name, arguments, cancellationToken);
                return Result(id, w =>
                {
                    w.WriteStartArray("content");
                    w.WriteStartObject();
                    w.WriteString("type", "text");
                    w.WriteString("text", result.Text);
                    w.WriteEndObject();
                    w.WriteEndArray();
                    w.WriteBoolean("isError", result.IsError);
                    if (result.Meta is { Count: > 0 } meta)
                    {
                        w.WriteStartObject("_meta");
                        foreach (var (key, value) in meta) w.WriteBoolean(key, value);
                        w.WriteEndObject();
                    }
                });
            }
            case McpProtocol.Methods.ResourcesList:
            {
                var resources = await handler.ListResourcesAsync(cancellationToken);
                return Result(id, w =>
                {
                    w.WriteStartArray("resources");
                    foreach (var r in resources)
                    {
                        w.WriteStartObject();
                        w.WriteString("uri", r.Uri);
                        w.WriteString("name", r.Name);
                        w.WriteString("title", r.Title);
                        w.WriteString("description", r.Description);
                        w.WriteString("mimeType", r.MimeType);
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                });
            }
            case McpProtocol.Methods.ResourceTemplatesList:
            {
                var templates = await handler.ListResourceTemplatesAsync(cancellationToken);
                return Result(id, w =>
                {
                    w.WriteStartArray("resourceTemplates");
                    foreach (var t in templates)
                    {
                        w.WriteStartObject();
                        w.WriteString("uriTemplate", t.UriTemplate);
                        w.WriteString("name", t.Name);
                        w.WriteString("title", t.Title);
                        w.WriteString("description", t.Description);
                        w.WriteString("mimeType", t.MimeType);
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                });
            }
            case McpProtocol.Methods.ResourcesRead:
            {
                var uri = String(parameters, "uri", required: true)!;
                if (uri.Length > 2048) throw new McpException(McpProtocol.InvalidParams, "Invalid params: 'uri' is too long.");
                var contents = await handler.ReadResourceAsync(uri, cancellationToken)
                    ?? throw new McpException(McpProtocol.ResourceNotFound, "Resource not found.");
                return Result(id, w =>
                {
                    w.WriteStartArray("contents");
                    w.WriteStartObject();
                    w.WriteString("uri", contents.Uri);
                    w.WriteString("mimeType", contents.MimeType);
                    w.WriteString("text", contents.Text);
                    w.WriteEndObject();
                    w.WriteEndArray();
                });
            }
            default:
                throw new McpException(McpProtocol.MethodNotFound, "Method not found.");
        }
    }

    private static readonly JsonDocument EmptyObject = JsonDocument.Parse("{}");

    private static void WriteTool(Utf8JsonWriter w, McpTool tool)
    {
        w.WriteStartObject();
        w.WriteString("name", tool.Name);
        w.WriteString("title", tool.Title);
        w.WriteString("description", tool.Description);
        w.WritePropertyName("inputSchema");
        tool.WriteInputSchema(w);
        w.WriteStartObject("annotations");
        w.WriteString("title", tool.Title);
        w.WriteBoolean("readOnlyHint", tool.Annotations.ReadOnly);
        w.WriteBoolean("destructiveHint", tool.Annotations.Destructive);
        w.WriteBoolean("idempotentHint", tool.Annotations.Idempotent);
        w.WriteBoolean("openWorldHint", tool.Annotations.OpenWorld);
        w.WriteEndObject();
        w.WriteEndObject();
    }

    /// <summary>A string member of <paramref name="parameters"/>; missing (when required) or not a string ⇒ <c>-32602</c>.</summary>
    private static string? String(JsonElement parameters, string name, bool required)
    {
        if (parameters.ValueKind != JsonValueKind.Object || !parameters.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return required ? throw new McpException(McpProtocol.InvalidParams, $"Invalid params: '{name}' is required.") : null;
        return value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : throw new McpException(McpProtocol.InvalidParams, $"Invalid params: '{name}' must be a string.");
    }

    private static byte[] Result(JsonElement id, Action<Utf8JsonWriter> writeResult) => Write(w =>
    {
        w.WriteStartObject();
        w.WriteString("jsonrpc", "2.0");
        WriteId(w, id);
        w.WriteStartObject("result");
        writeResult(w);
        w.WriteEndObject();
        w.WriteEndObject();
    });

    private static void WriteError(Utf8JsonWriter w, JsonElement id, int code, string message)
    {
        w.WriteStartObject();
        w.WriteString("jsonrpc", "2.0");
        WriteId(w, id);
        w.WriteStartObject("error");
        w.WriteNumber("code", code);
        w.WriteString("message", message);
        w.WriteEndObject();
        w.WriteEndObject();
    }

    private static void WriteId(Utf8JsonWriter w, JsonElement id)
    {
        w.WritePropertyName("id");
        switch (id.ValueKind)
        {
            case JsonValueKind.String: w.WriteStringValue(id.GetString()); break;
            case JsonValueKind.Number: w.WriteNumberValue(id.GetInt64()); break;
            default: w.WriteNullValue(); break;
        }
    }

    private static JsonElement Id(JsonElement message) =>
        message.TryGetProperty("id", out var id) && id.ValueKind is JsonValueKind.String or JsonValueKind.Number && (id.ValueKind != JsonValueKind.Number || id.TryGetInt64(out _))
            ? id : default;

    private static byte[] Write(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            write(w);
        return buffer.WrittenSpan.ToArray();
    }
}
