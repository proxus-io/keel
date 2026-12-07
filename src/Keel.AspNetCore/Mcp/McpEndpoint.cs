using System.Globalization;
using Keel.AspNetCore.Http;
using Keel.Mcp;
using Keel.Runtime;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;

namespace Keel.AspNetCore.Mcp;

/// <summary>
/// <c>/mcp</c> — the MCP Streamable HTTP transport (stateless), run inside <see cref="KeelHandler"/> like every REST endpoint, so the
/// caller is authenticated with the same bearer token (401 without), resolved by the user directory (403 deactivated / suspended) and
/// traced as operation <c>mcp</c>. Per request:
/// <list type="number">
/// <item>Only POST carries messages; GET (no server-initiated stream is offered) and DELETE (no sessions) are 405.</item>
/// <item><c>Origin</c>, when sent, must be the server's own origin or one of <see cref="KeelMcpOptions.AllowedOrigins"/> ⇒ else 403.</item>
/// <item>An <c>MCP-Protocol-Version</c> header must name a supported revision ⇒ else 400. <c>Accept</c> must allow JSON or SSE ⇒ else 406.</item>
/// <item>Per-user rate limit (<see cref="McpRateLimiter"/>) ⇒ 429 with <c>Retry-After</c>; body as JSON, at most
/// <see cref="KeelMcpOptions.MaxRequestBytes"/> (415 / 413).</item>
/// <item><see cref="McpServer"/> answers with a JSON-RPC response (<c>application/json</c>, or one SSE <c>message</c> event when the
/// client accepts only <c>text/event-stream</c>), or 202 for notifications.</item>
/// </list>
/// </summary>
internal static class McpEndpoint
{
    public static async Task HandleAsync(KeelCall call)
    {
        var http = call.Http;
        var options = call.Runtime.Options.Mcp;
        if (!options.Enabled) throw new KeelNotFoundException();
        if (!HttpMethods.IsPost(http.Request.Method))
        {
            http.Response.Headers.Allow = "POST";
            throw new KeelHttpException(StatusCodes.Status405MethodNotAllowed, "Send MCP messages with POST; this server offers no stream or session.");
        }
        if (!OriginAllowed(http, options)) throw new KeelForbiddenException("The request origin is not allowed.");
        if (http.Request.Headers.TryGetValue(McpProtocol.VersionHeader, out var version) && !McpProtocol.IsSupported(version.ToString()))
            throw new KeelQueryException($"Unsupported {McpProtocol.VersionHeader}; supported: {string.Join(", ", McpProtocol.SupportedVersions)}.");
        var sse = Negotiate(http.Request.Headers.Accept.ToString());
        var limiter = http.RequestServices.GetRequiredService<McpRateLimiter>();
        if (!limiter.TryTake(call.User.TenantId, call.User.UserId, options, out var retryAfter))
        {
            http.Response.Headers.RetryAfter = ((int)retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);
            throw new KeelHttpException(StatusCodes.Status429TooManyRequests, "Too many MCP requests; retry later.");
        }
        call.Activity?.SetTag("keel.channel", McpRestBridge.Channel);
        using var body = await RequestBody.ReadJsonAsync(http, options.MaxRequestBytes);
        var reply = await McpServer.HandleAsync(body.WrittenMemory, new KeelMcpHandler(call), call.Aborted);
        http.Response.Headers.CacheControl = "no-store";
        if (!reply.HasBody)
        {
            http.Response.StatusCode = StatusCodes.Status202Accepted;
            return;
        }
        if (!sse)
        {
            await JsonResponse.SendBytesAsync(http, reply.Json!);
            return;
        }
        http.Response.StatusCode = StatusCodes.Status200OK;
        http.Response.ContentType = "text/event-stream";
        await http.Response.Body.WriteAsync("event: message\ndata: "u8.ToArray(), call.Aborted);
        await http.Response.Body.WriteAsync(reply.Json!, call.Aborted);
        await http.Response.Body.WriteAsync("\n\n"u8.ToArray(), call.Aborted);
    }

    /// <summary>
    /// DNS-rebinding protection: browsers always send <c>Origin</c> on cross-origin POSTs; it must match the request's own scheme and host or
    /// a configured origin. Clients that send none (desktop apps, CLIs) pass.
    /// </summary>
    internal static bool OriginAllowed(HttpContext http, KeelMcpOptions options)
    {
        var header = http.Request.Headers.Origin;
        if (header.Count == 0) return true;
        if (header.Count > 1 || !Uri.TryCreate(header.ToString(), UriKind.Absolute, out var origin) || origin.Scheme is not ("http" or "https"))
            return false;
        if (string.Equals(origin.Scheme, http.Request.Scheme, StringComparison.OrdinalIgnoreCase)
            && string.Equals(origin.Authority, http.Request.Host.Value, StringComparison.OrdinalIgnoreCase))
            return true;
        var text = origin.GetLeftPart(UriPartial.Authority);
        return options.AllowedOrigins.Any(o => string.Equals(o, text, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>JSON unless the client accepts only SSE; neither ⇒ 406. A missing <c>Accept</c> means JSON.</summary>
    internal static bool Negotiate(string accept)
    {
        if (accept.Length == 0) return false;
        bool json = false, sse = false;
        if (MediaTypeHeaderValue.TryParseList([accept], out var types))
            foreach (var type in types)
            {
                var name = type.MediaType.Value ?? "";
                if (type.Quality is 0) continue;
                if (name is "*/*" or "application/*" || name.Equals("application/json", StringComparison.OrdinalIgnoreCase)) json = true;
                if (name.Equals("text/event-stream", StringComparison.OrdinalIgnoreCase)) sse = true;
            }
        if (json) return false;
        if (sse) return true;
        throw new KeelHttpException(StatusCodes.Status406NotAcceptable, "Accept application/json or text/event-stream.");
    }
}
