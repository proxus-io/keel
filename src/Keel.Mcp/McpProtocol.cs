namespace Keel.Mcp;

/// <summary>Protocol constants: supported MCP revisions, JSON-RPC error codes and method names.</summary>
public static class McpProtocol
{
    /// <summary>The newest revision this server speaks (answered when a client asks for an unknown one).</summary>
    public const string LatestVersion = "2025-06-18";

    /// <summary>Revisions accepted in <c>initialize</c> and in the <c>MCP-Protocol-Version</c> header (newest first).</summary>
    public static readonly IReadOnlyList<string> SupportedVersions = ["2025-11-25", "2025-06-18", "2025-03-26"];

    /// <summary>The HTTP header carrying the negotiated revision on every request after <c>initialize</c>.</summary>
    public const string VersionHeader = "MCP-Protocol-Version";

    public static bool IsSupported(string? version) => version is not null && SupportedVersions.Contains(version, StringComparer.Ordinal);

    // JSON-RPC 2.0 error codes.
    public const int ParseError = -32700;
    public const int InvalidRequest = -32600;
    public const int MethodNotFound = -32601;
    public const int InvalidParams = -32602;
    public const int InternalError = -32603;
    /// <summary>MCP: the requested resource does not exist (or is not visible to the caller).</summary>
    public const int ResourceNotFound = -32002;

    public static class Methods
    {
        public const string Initialize = "initialize";
        public const string Ping = "ping";
        public const string ToolsList = "tools/list";
        public const string ToolsCall = "tools/call";
        public const string ResourcesList = "resources/list";
        public const string ResourceTemplatesList = "resources/templates/list";
        public const string ResourcesRead = "resources/read";
        public const string Initialized = "notifications/initialized";
    }
}

/// <summary>A JSON-RPC error answered to the client: <see cref="Code"/> and a client-safe <see cref="Exception.Message"/>.</summary>
public sealed class McpException(int code, string message) : Exception(message)
{
    public int Code { get; } = code;
}
