using System.Text.Json;
using Keel.AspNetCore.Http;
using Keel.Runtime;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Keel.AspNetCore.Mcp;

/// <summary>The outcome of one in-process REST call: status, body bytes and the <c>ETag</c> (row version) when one was sent.</summary>
internal sealed record RestResult(int Status, byte[] Body, string? ETag)
{
    public bool IsSuccess => Status is >= 200 and < 300;
}

/// <summary>
/// Runs an MCP tool through the REST handler it mirrors, in process: a request context is built with the caller's principal, services,
/// locale headers and the channel marker <c>mcp</c> (<see cref="KeelCall.ChannelItem"/>, recorded in the audit rows), the route values and
/// the JSON body, and handed to the same <see cref="KeelHandler.Wrap"/>ped delegate the REST route uses. So every rule of the REST API
/// applies unchanged — token claims, user directory (deactivation, suspension), permissions, validation, business logic, auto numbering,
/// audit, outbox, live events, problem codes and metrics — and MCP cannot drift from it.
/// </summary>
internal static class McpRestBridge
{
    public static readonly RequestDelegate Query = KeelHandler.Wrap("query", DataEndpoints.QueryAsync);
    public static readonly RequestDelegate Get = KeelHandler.Wrap("get", ObjectEndpoints.GetAsync);
    public static readonly RequestDelegate Create = KeelHandler.Wrap("create", ObjectEndpoints.CreateAsync);
    public static readonly RequestDelegate Update = KeelHandler.Wrap("update", ObjectEndpoints.PatchAsync);
    public static readonly RequestDelegate Delete = KeelHandler.Wrap("delete", ObjectEndpoints.DeleteAsync);
    public static readonly RequestDelegate Action = KeelHandler.Wrap("action", ActionEndpoints.RunAsync);
    public static readonly RequestDelegate Series = KeelHandler.Wrap("telemetry.series", TrendEndpoints.SeriesAsync);
    public static readonly RequestDelegate Neighbors = KeelHandler.Wrap("graph.neighbors", GraphEndpoints.NeighborsAsync);
    public static readonly RequestDelegate Expand = KeelHandler.Wrap("graph.expand", GraphEndpoints.ExpandAsync);
    public static readonly RequestDelegate Path = KeelHandler.Wrap("graph.path", GraphEndpoints.PathAsync);
    public static readonly RequestDelegate ObjectSeries = KeelHandler.Wrap("series.query", SeriesEndpoints.QueryAsync);
    public static readonly RequestDelegate BusinessTime = KeelHandler.Wrap("businessTime.op", BusinessTimeEndpoints.PostAsync);

    /// <summary>The channel recorded for MCP calls (<c>keel.audit_log.channel</c>).</summary>
    public const string Channel = "mcp";

    private static readonly string[] ForwardedHeaders = [I18n.LocaleResolver.Header, "Accept-Language"];

    public static async Task<RestResult> InvokeAsync(KeelCall call, RequestDelegate handler, string method, string path,
        RouteValueDictionary routes, byte[]? body, string? ifMatch, string? reason, TimeSpan timeout)
    {
        var outer = call.Http;
        var http = new DefaultHttpContext
        {
            RequestServices = outer.RequestServices,
            User = outer.User,
            TraceIdentifier = outer.TraceIdentifier,
        };
        http.Items[KeelCall.ChannelItem] = Channel;
        http.Connection.RemoteIpAddress = outer.Connection.RemoteIpAddress;
        var request = http.Request;
        request.Method = method;
        request.Scheme = outer.Request.Scheme;
        request.Host = outer.Request.Host;
        request.PathBase = outer.Request.PathBase;
        request.Path = path;
        request.RouteValues = routes;
        foreach (var name in ForwardedHeaders)
            if (outer.Request.Headers.TryGetValue(name, out var value)) request.Headers[name] = value;
        if (ifMatch is not null) request.Headers.IfMatch = ifMatch;
        if (reason is not null) request.Headers[call.Runtime.Options.AuditReasonHeader] = reason;
        if (body is not null)
        {
            request.ContentType = "application/json";
            request.ContentLength = body.Length;
            request.Body = new MemoryStream(body, writable: false);
        }
        using var output = new MemoryStream();
        http.Response.Body = output;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(call.Aborted);
        deadline.CancelAfter(timeout);
        http.RequestAborted = deadline.Token;
        await handler(http);
        call.Aborted.ThrowIfCancellationRequested();
        if (deadline.IsCancellationRequested && output.Length == 0)
            return Problem(new KeelTimeoutException(), call); // KeelHandler treats a cancelled request as "client went away" and writes nothing
        return new RestResult(http.Response.StatusCode, output.ToArray(), http.Response.Headers.ETag.ToString() is { Length: > 0 } etag ? etag : null);
    }

    /// <summary>A problem result built here (same shape as <see cref="KeelProblem"/>), for failures before or around the REST call.</summary>
    public static RestResult Problem(KeelException error, KeelCall call)
    {
        using var buffer = new PooledBufferWriter(256);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteNumber("status", error.StatusCode);
            w.WriteString("detail", KeelProblem.Localize(error, call.Text, call.Runtime.Registry));
            if (error.Code is { } code) w.WriteString("code", code);
            w.WriteString("traceId", KeelProblem.TraceId(call.Http));
            w.WriteEndObject();
        }
        return new RestResult(error.StatusCode, buffer.WrittenSpan.ToArray(), null);
    }
}
