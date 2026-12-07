using System.Text.Json;

namespace Keel.Tooling.Emit;

/// <summary>Real-time change notifications (<c>GET /api/events</c>, server-sent events).</summary>
public static partial class OpenApiEmitter
{
    private static void EventsPath(Utf8JsonWriter w)
    {
        w.WriteStartObject("/api/events");
        w.WriteStartObject("get");
        Operation(w, "streamEvents",
            "Change notifications of the caller's tenant as server-sent events (hello, change, alarm, ping, reset, reauth). Events carry entity, "
            + "operation, ids (null = entity-wide), versions and self — never values; clients refetch through the secured API. Only changes "
            + "the caller could read are delivered. The stream ends at the token's expiry (event reauth).", "Live");
        w.WriteStartObject("responses");
        w.WriteStartObject("200");
        w.WriteString("description",
            "text/event-stream. change data: {\"entity\":\"Module.Entity\",\"op\":\"create|update|delete\",\"ids\":[uuid]|null,\"versions\":[string]|null,\"self\":bool}. "
            + "alarm data: {\"op\":\"raise|ack|clear|shelve|unshelve|comment|close|reraise|change\",\"id\":uuid|null,\"severity\":\"info|warning|critical\"|null,\"self\":bool} (never values; \"change\" without id for callers whose scope access is per object).");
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
}
