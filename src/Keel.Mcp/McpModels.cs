using System.Text.Json;

namespace Keel.Mcp;

/// <summary>Behavior hints of a tool (MCP <c>ToolAnnotations</c>); clients use them to ask for confirmation, never as a security boundary.</summary>
public sealed record McpToolAnnotations(bool ReadOnly, bool Destructive, bool Idempotent, bool OpenWorld = false);

/// <summary>
/// A tool as listed by <c>tools/list</c>. <see cref="WriteInputSchema"/> writes its JSON Schema object (type <c>object</c>) — built per
/// caller, so enums of entity or action ids can be trimmed to what the caller may use.
/// </summary>
public sealed record McpTool(string Name, string Title, string Description, Action<Utf8JsonWriter> WriteInputSchema, McpToolAnnotations Annotations);

/// <summary>The result of <c>tools/call</c>: one text content item; <see cref="IsError"/> marks a tool-level failure the model can read.</summary>
public sealed record McpToolResult(string Text, bool IsError = false)
{
    /// <summary>Extra boolean <c>_meta</c> entries of the result, e.g. <c>keel/untrusted</c>.</summary>
    public IReadOnlyDictionary<string, bool>? Meta { get; init; }
}

/// <summary>A concrete resource of <c>resources/list</c>.</summary>
public sealed record McpResource(string Uri, string Name, string Title, string Description, string MimeType);

/// <summary>A parameterized resource of <c>resources/templates/list</c> (RFC 6570 URI template).</summary>
public sealed record McpResourceTemplate(string UriTemplate, string Name, string Title, string Description, string MimeType);

/// <summary>The text contents of one resource (<c>resources/read</c>).</summary>
public sealed record McpResourceContents(string Uri, string MimeType, string Text);

/// <summary>What <c>initialize</c> answers about the server.</summary>
public sealed record McpServerInfo(string Name, string Title, string Version, string? Instructions);

/// <summary>
/// The application side of one MCP request (created per HTTP request: it knows the authenticated caller). Methods throw
/// <see cref="McpException"/> for protocol errors (unknown tool, invalid params); everything else becomes <c>-32603</c> without details.
/// </summary>
public interface IMcpHandler
{
    McpServerInfo Info { get; }

    ValueTask<IReadOnlyList<McpTool>> ListToolsAsync(CancellationToken cancellationToken);

    /// <summary>Runs <paramref name="name"/>; <paramref name="arguments"/> is the <c>arguments</c> object (an empty object when absent).</summary>
    ValueTask<McpToolResult> CallToolAsync(string name, JsonElement arguments, CancellationToken cancellationToken);

    ValueTask<IReadOnlyList<McpResource>> ListResourcesAsync(CancellationToken cancellationToken);

    ValueTask<IReadOnlyList<McpResourceTemplate>> ListResourceTemplatesAsync(CancellationToken cancellationToken);

    /// <summary>The resource's contents, or null when it does not exist or is not visible (one answer: <c>-32002</c>).</summary>
    ValueTask<McpResourceContents?> ReadResourceAsync(string uri, CancellationToken cancellationToken);
}
