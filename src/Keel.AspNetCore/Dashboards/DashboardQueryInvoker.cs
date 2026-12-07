using System.Text.Json;
using Keel.AspNetCore.Alarms;
using Keel.AspNetCore.Http;
using Keel.Runtime.Dashboards.Query;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Keel.AspNetCore.Dashboards;

/// <summary>The answer of one in-process API call: HTTP status and body (empty after a timeout).</summary>
internal sealed record InnerResponse(int Status, byte[] Body, bool TimedOut = false)
{
    public bool IsSuccess => Status is >= 200 and < 300 && !TimedOut;
}

/// <summary>
/// Runs a widget query through the REST handler of the regular API, in process and AS THE VIEWER: a request context with the caller's
/// principal and the headers that shape the answer (locale, formatting locale, device zone, view-as), in a fresh service scope, handed to
/// the same <see cref="KeelHandler.Wrap"/>ped delegate under the same operation name as the REST route. So every rule of the regular API
/// applies unchanged — token claims, user directory, view-as read-only operations, permissions (type, row and member level), criteria
/// validation, limits, statement timeouts and problem codes — and a dashboard can never read more than the viewer could through /api/data.
/// </summary>
internal static class DashboardQueryInvoker
{
    private static readonly RequestDelegate Query = KeelHandler.Wrap("query", DataEndpoints.QueryAsync);
    private static readonly RequestDelegate Series = KeelHandler.Wrap("telemetry.series", TrendEndpoints.SeriesAsync);
    private static readonly RequestDelegate ObjectSeries = KeelHandler.Wrap("series.query", SeriesEndpoints.QueryAsync);
    private static readonly RequestDelegate Latest = KeelHandler.Wrap("series.latest", SeriesEndpoints.LatestAsync);
    private static readonly RequestDelegate Alarms = KeelHandler.Wrap("alarms", AlarmEndpoints.ListAsync);

    /// <summary>The headers forwarded from the dashboard request (everything else, e.g. the audit reason, stays behind).</summary>
    private static readonly string[] Forwarded =
    [
        I18n.LocaleResolver.Header, "Accept-Language", KeelCall.FormatLocaleHeader, KeelCall.DeviceZoneHeader, ViewAsGate.Header,
    ];

    /// <summary>The audit channel of these calls (reads are not audited; kept for consistency with MCP and schedules).</summary>
    public const string Channel = "dashboard";

    public static async Task<InnerResponse> InvokeAsync(HttpContext outer, InnerCall call, TimeSpan timeout, CancellationToken ct)
    {
        var handler = HandlerOf(call);
        await using var scope = outer.RequestServices.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
        var http = new DefaultHttpContext
        {
            RequestServices = scope.ServiceProvider,
            User = outer.User,
            TraceIdentifier = outer.TraceIdentifier,
        };
        http.Items[KeelCall.ChannelItem] = Channel;
        // An in-process caller (a scheduled snapshot) runs as a framework-resolved reader, not as outer.User: the inner calls keep it.
        if (outer.Items.TryGetValue(KeelCall.RunAsItem, out var runAs) && runAs is RunAsIdentity) http.Items[KeelCall.RunAsItem] = runAs;
        http.Connection.RemoteIpAddress = outer.Connection.RemoteIpAddress;
        var request = http.Request;
        request.Method = call.Method;
        request.Scheme = outer.Request.Scheme;
        request.Host = outer.Request.Host;
        request.PathBase = outer.Request.PathBase;
        request.Path = call.Path;
        var routes = new RouteValueDictionary();
        if (call.EntityId is { } entity) routes["entityId"] = entity;
        if (call.ObjectId is { } id) routes["id"] = id.ToString("D");
        request.RouteValues = routes;
        if (call.Query is { } query) request.QueryString = new QueryString(query);
        foreach (var name in Forwarded)
            if (outer.Request.Headers.TryGetValue(name, out var value)) request.Headers[name] = value;
        if (call.Body is { } body)
        {
            request.ContentType = "application/json";
            request.ContentLength = body.Length;
            request.Body = new MemoryStream(body, writable: false);
        }
        using var output = new MemoryStream();
        http.Response.Body = output;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout);
        http.RequestAborted = deadline.Token;
        await handler(http);
        ct.ThrowIfCancellationRequested();
        // KeelHandler treats a cancelled request as "client went away" and writes nothing.
        if (deadline.IsCancellationRequested && output.Length == 0) return new InnerResponse(StatusCodes.Status504GatewayTimeout, [], TimedOut: true);
        return new InnerResponse(http.Response.StatusCode, output.ToArray());
    }

    private static RequestDelegate HandlerOf(InnerCall call) => call.Path switch
    {
        "/api/series/latest" => Latest,
        "/api/alarms" => Alarms,
        _ when call.Path.StartsWith("/api/telemetry/", StringComparison.Ordinal) => Series,
        _ when call.Path.EndsWith("/series/query", StringComparison.Ordinal) => ObjectSeries,
        _ when call.Path.EndsWith("/query", StringComparison.Ordinal) => Query,
        _ => throw new InvalidOperationException("Unknown dashboard query route."),
    };

    /// <summary>
    /// The result of a failed call: 403 / 404 (and 401) are <c>forbidden</c> without any detail — the same for an unknown entity, a denied
    /// type and an unreadable object, so nothing about the data is revealed; validation and limit errors keep the regular API's code and
    /// (translated) message; timeouts are <c>timeout</c>; anything else a generic <c>internal</c> error.
    /// </summary>
    public static DashboardQueryResult Failure(string widget, string reference, InnerResponse response)
    {
        if (response.TimedOut) return DashboardQueryResult.Fail(widget, reference, "timeout", "The query took too long.");
        switch (response.Status)
        {
            case StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound:
                return DashboardQueryResult.Deny(widget, reference);
            case >= 500 and not StatusCodes.Status503ServiceUnavailable:
                return DashboardQueryResult.Fail(widget, reference, "internal", "An unexpected error occurred.");
        }
        string? code = null, detail = null;
        try
        {
            using var doc = JsonDocument.Parse(response.Body);
            if (doc.RootElement.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String) code = c.GetString();
            if (doc.RootElement.TryGetProperty("detail", out var d) && d.ValueKind == JsonValueKind.String) detail = d.GetString();
        }
        catch (JsonException)
        {
            // not a problem document: keep the generic texts
        }
        var fallback = response.Status == StatusCodes.Status503ServiceUnavailable ? "timeout" : "invalid";
        return DashboardQueryResult.Fail(widget, reference, code ?? fallback, detail ?? "The query is invalid.");
    }
}
