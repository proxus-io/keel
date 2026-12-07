using System.Text.Json;

namespace Keel.Tooling.Emit;

/// <summary>Real-time change notifications (<c>GET /api/events</c>, server-sent events) and live telemetry subscriptions
/// (<c>PUT /api/live/subscriptions</c>).</summary>
public static partial class OpenApiEmitter
{
    private static void EventsPath(Utf8JsonWriter w)
    {
        w.WriteStartObject("/api/events");
        w.WriteStartObject("get");
        Operation(w, "streamEvents",
            "Change notifications of the caller's tenant as server-sent events (hello, change, alarm, telemetry, gap, ping, reset, reauth). Events carry entity, "
            + "operation, ids (null = entity-wide), versions and self — never values; clients refetch through the secured API. Only changes "
            + "the caller could read are delivered. The stream ends at the token's expiry (event reauth). hello carries the connection id that "
            + "PUT /api/live/subscriptions names; telemetry and gap events answer those subscriptions.", "Live");
        w.WriteStartObject("responses");
        w.WriteStartObject("200");
        w.WriteString("description",
            "text/event-stream. change data: {\"entity\":\"Module.Entity\",\"op\":\"create|update|delete\",\"ids\":[uuid]|null,\"versions\":[string]|null,\"self\":bool}. "
            + "alarm data: {\"op\":\"raise|ack|clear|shelve|unshelve|comment|close|reraise|change\",\"id\":uuid|null,\"severity\":\"info|warning|critical\"|null,\"self\":bool} (never values; \"change\" without id for callers whose scope access is per object). "
            + "hello data: {\"heartbeat\":int,\"expiresAt\":date-time,\"connection\":string}. telemetry data: {\"key\":string,\"seq\":int,\"t\":[epoch ms],\"values\":{field:[number|null]}}. "
            + "gap data: {\"key\":string,\"from\":epoch ms} (backfill that subscription from history).");
        w.WriteStartObject("content");
        w.WriteStartObject("text/event-stream");
        w.WriteStartObject("schema");
        w.WriteString("type", "string");
        w.WriteEndObject();
        w.WriteEndObject();
        w.WriteEndObject();
        w.WriteEndObject();
        foreach (var (status, text) in new[] { ("429", "Too many streams for this user (Retry-After)."), ("503", "Too many streams on this server (Retry-After).") })
        {
            w.WriteStartObject(status);
            w.WriteString("description", text);
            w.WriteStartObject("content");
            w.WriteStartObject("application/problem+json");
            w.WritePropertyName("schema");
            Ref(w, "ProblemDetails");
            w.WriteEndObject();
            w.WriteEndObject();
            w.WriteEndObject();
        }
        Problems(w);
        w.WriteEndObject();
        w.WriteEndObject();
        w.WriteEndObject();
    }

    private static void LiveSubscriptionsPath(Utf8JsonWriter w)
    {
        w.WriteStartObject("/api/live/subscriptions");
        w.WriteStartObject("put");
        Operation(w, "putLiveSubscriptions",
            "Replaces the live telemetry subscriptions of one of the caller's own event streams on this node ([] clears them). Each item is "
            + "compiled as the caller: a telemetry entity with readable numeric fields (optional splitBy member and criteria filter), or an "
            + "entity with time series with ids and series names; the caller's row-level read predicate must be evaluable in memory. "
            + "Rejected items carry a reason; at most 50 subscriptions per connection.", "Live");
        Body(w, "LiveSubscriptionRequest");
        Responses(w, ("200", "LiveSubscriptionResult", "Accepted keys and rejected items with their reasons."));
        w.WriteEndObject();
        w.WriteEndObject();
    }

    internal static void LiveSchemas(Utf8JsonWriter w)
    {
        Schema(w, "LiveSubscription", """{"type":"object","required":["key","entity","mode"],"additionalProperties":false,"properties":{"key":{"type":"string","maxLength":128},"entity":{"type":"string"},"filter":{},"fields":{"type":"array","maxItems":50,"items":{"type":"string"}},"ids":{"type":"array","maxItems":200,"items":{"type":"string","format":"uuid"}},"splitBy":{"type":["string","null"]},"mode":{"type":"string","enum":["last","window"]},"maxHz":{"type":"number","exclusiveMinimum":0,"maximum":10}}}""");
        Schema(w, "LiveSubscriptionRequest", """{"type":"object","required":["connection","items"],"additionalProperties":false,"properties":{"connection":{"type":"string","maxLength":64},"items":{"type":"array","items":{"$ref":"#/components/schemas/LiveSubscription"}}}}""");
        Schema(w, "LiveSubscriptionResult", """{"type":"object","required":["accepted","rejected"],"properties":{"accepted":{"type":"array","items":{"type":"string"}},"rejected":{"type":"array","items":{"type":"object","required":["key","reason"],"properties":{"key":{"type":"string"},"reason":{"type":"string"}}}}}}""");
    }
}
