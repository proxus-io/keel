using System.Text.Json;

namespace Keel.Tooling.Emit;

/// <summary>Natural-language filters: <c>POST /api/ai/filter/{entityId}</c> (Keel:Ai, off by default).</summary>
public static partial class OpenApiEmitter
{
    private static void AiPaths(Utf8JsonWriter w)
    {
        const string tag = "AI";
        w.WriteStartObject("/api/ai/filter/{entityId}");
        w.WriteStartArray("parameters");
        Parameter(w, "entityId", "path", "string", required: true);
        w.WriteEndArray();
        w.WriteStartObject("post");
        Operation(w, "suggestFilter",
            "Turns a natural-language description into a filter suggestion for the list of the entity. The model only sees the fields the "
            + "caller's advanced filter builder offers (names, captions, types, enum values; never rows), and the answer is returned only as "
            + "criteria that pass the same validation as a query in user mode. Nothing is applied: the client shows it for confirmation. "
            + "404 unless Keel:Ai is active; 403 without Read; 422 ai.noFilter|ai.invalid|ai.refused|ai.tooComplex; 429 ai.rateLimited "
            + "(Retry-After); 503 ai.busy|ai.timeout|ai.unavailable.", tag);
        Body(w, "AiFilterRequest");
        Responses(w, ("200", "AiFilterSuggestion", "The suggested filter."), ("422", "ProblemDetails", "No usable filter."),
            ("429", "ProblemDetails", "Rate limited."), ("503", "ProblemDetails", "The AI provider is busy or unavailable."));
        w.WriteEndObject();
        w.WriteEndObject();
    }

    internal static void AiSchemas(Utf8JsonWriter w)
    {
        Schema(w, "AiFilterRequest", """{"type":"object","required":["text"],"additionalProperties":false,"properties":{"text":{"type":"string","maxLength":2000,"description":"The description (Keel:Ai:MaxTextLength, default 500)."},"locale":{"type":["string","null"],"description":"Reply language (one of the server's locales; default: the request locale)."},"timeZone":{"type":["string","null"],"description":"Ignored: relative dates use the caller's resolved zone (see /api/meta timeZone). Accepted for compatibility."}}}""");
        Schema(w, "AiFilterSuggestion", """{"type":"object","required":["criteria","explanation","warnings"],"properties":{"criteria":{"$ref":"#/components/schemas/Criteria"},"explanation":{"type":"string"},"warnings":{"type":"array","items":{"type":"string"}}}}""");
    }
}
