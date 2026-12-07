using System.Globalization;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using Keel.AspNetCore.Live;
using Keel.Runtime;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Keel.AspNetCore.Http;

/// <summary>
/// <c>GET /api/events</c>: a <c>text/event-stream</c> of change notifications for the caller's tenant, filtered per caller
/// (<see cref="Keel.Runtime.Live.LiveFilter"/>). Events never carry data: clients refetch through the secured API.
/// <code>
/// retry: 3000
/// event: hello   data: {"heartbeat":25,"expiresAt":"2026-12-05T14:00:00Z","connection":"…"}   (PUT /api/live/subscriptions names it)
/// event: alarm   data: {"op":"raise|ack|clear|…|change","id":"…"|null,"severity":"critical"|null,"self":false}  (see LiveHub.PublishAlarms)
/// event: change  id: 42  data: {"entity":"Inventory.Product","op":"create|update|delete","ids":["…"]|null,"versions":["812345"]|null,"self":false}
/// event: ping    data: {}                     (every HeartbeatSeconds without events)
/// event: reset   data: {"reason":"overflow|listener"}   (refetch everything)
/// event: reauth  data: {}                     (the token expires: reconnect with a fresh one; the stream ends)
/// event: telemetry data: {"key":"…","seq":7,"t":[ms],"values":{"Value":[21.5],…}}   (live telemetry, see TelemetrySubscriptions)
/// event: gap     data: {"key":"…","from":ms}  (telemetry frames were lost: backfill that subscription from history)
/// </code>
/// The stream ends at the token's <c>exp</c> (capped at <c>Keel:Live:MaxConnectionMinutes</c>) and when the host stops. Limits:
/// <c>MaxConnectionsPerUser</c> ⇒ 429 (<c>Retry-After: 60</c>), <c>MaxConnections</c> per node ⇒ 503 (<c>Retry-After: 30</c>). The request
/// span ends after <c>hello</c>; the request-duration metric of <c>op=events</c> measures the connection's lifetime.
/// </summary>
public static class LiveEndpoints
{
    public static async Task StreamAsync(KeelCall call)
    {
        ArgumentNullException.ThrowIfNull(call);
        var options = call.Runtime.Options.Live;
        if (!options.IsActive) throw new KeelNotFoundException("Unknown endpoint.");
        var http = call.Http;
        var now = call.Runtime.Time.GetUtcNow();
        var expiresAt = now + options.MaxConnectionDuration;
        if (http.User.FindFirst("exp")?.Value is { } exp && long.TryParse(exp, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            && DateTimeOffset.FromUnixTimeSeconds(Math.Min(seconds, 253402300799)) is var tokenExpiry && tokenExpiry < expiresAt)
            expiresAt = tokenExpiry;
        if (call.ViewAs is { } viewAs && viewAs.ExpiresAt < expiresAt) expiresAt = viewAs.ExpiresAt; // view-as ends with its token
        var subscription = call.Runtime.Live.TryAdd(call.User, call.Permissions, out var rejection, call.ViewAs?.Admin);
        if (subscription is null)
        {
            var user = rejection == LiveRejection.UserLimit;
            http.Response.Headers.RetryAfter = user ? "60" : "30";
            throw new Http.KeelHttpException(user ? StatusCodes.Status429TooManyRequests : StatusCodes.Status503ServiceUnavailable,
                user ? "Too many open event streams for this user." : "Too many open event streams on this server.");
        }
        using (subscription)
        {
            var lifetime = http.RequestServices.GetService<IHostApplicationLifetime>();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, lifetime?.ApplicationStopping ?? default);
            http.Response.Headers["X-Accel-Buffering"] = "no";
            http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
            var items = Items(call, subscription, expiresAt, stop.Token);
            await TypedResults.ServerSentEvents(items).ExecuteAsync(http);
        }
    }

    private static async IAsyncEnumerable<SseItem<string>> Items(KeelCall call, LiveSubscription subscription, DateTimeOffset expiresAt,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var options = call.Runtime.Options.Live;
        var time = call.Runtime.Time;
        yield return new SseItem<string>(Hello(options.Heartbeat, expiresAt, subscription.ConnectionId), "hello") { ReconnectionInterval = TimeSpan.FromSeconds(3) };
        call.Activity?.Stop(); // no hour-long request span
        long sequence = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            var remaining = expiresAt - time.GetUtcNow();
            if (remaining <= TimeSpan.Zero)
            {
                yield return new SseItem<string>("{}", "reauth");
                yield break;
            }
            var state = await WaitAsync(subscription, remaining < options.Heartbeat ? remaining : options.Heartbeat, time, cancellationToken);
            if (state == Wait.Ended) yield break;
            if (state == Wait.Timeout)
            {
                if (expiresAt > time.GetUtcNow()) yield return new SseItem<string>("{}", "ping");
                continue;
            }
            if (subscription.TakeOverflow())
            {
                yield return new SseItem<string>(LiveHub.ResetJson("overflow"), LiveHub.ResetEvent) { EventId = (++sequence).ToString(CultureInfo.InvariantCulture) };
                continue;
            }
            while (subscription.TryRead(out var message))
                yield return new SseItem<string>(message.Data, message.Event) { EventId = (++sequence).ToString(CultureInfo.InvariantCulture) };
        }
    }

    private enum Wait : byte { Data, Timeout, Ended }

    private static async ValueTask<Wait> WaitAsync(LiveSubscription subscription, TimeSpan timeout, TimeProvider time, CancellationToken cancellationToken)
    {
        using var timer = new CancellationTokenSource(timeout, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timer.Token);
        try
        {
            return await subscription.Reader.WaitToReadAsync(linked.Token) ? Wait.Data : Wait.Ended;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Wait.Timeout;
        }
        catch (OperationCanceledException)
        {
            return Wait.Ended;
        }
    }

    private static string Hello(TimeSpan heartbeat, DateTimeOffset expiresAt, string connection) =>
        "{\"heartbeat\":" + ((int)heartbeat.TotalSeconds).ToString(CultureInfo.InvariantCulture)
        + ",\"expiresAt\":\"" + expiresAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)
        + "\",\"connection\":\"" + connection + "\"}";
}
