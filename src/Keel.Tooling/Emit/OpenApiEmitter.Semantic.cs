using System.Text.Json;

namespace Keel.Tooling.Emit;

/// <summary>Linked data (<c>Keel:Semantic</c>): the JSON-LD context and the <c>application/ld+json</c> form of the object GET.</summary>
public static partial class OpenApiEmitter
{
    private const string JsonLd = "application/ld+json";

    private static void SemanticContextPath(Utf8JsonWriter w)
    {
        w.WriteStartObject("/api/semantic/context");
        w.WriteStartObject("get");
        Operation(w, "getSemanticContext",
            "JSON-LD 1.1 context of the caller's readable entities and members (entity id → class IRI with a type-scoped context of member " +
            "names → property IRIs). Cached per role set; ETag / If-None-Match. 404 when Keel:Semantic:Enabled is off.", "Semantic");
        w.WriteStartObject("responses");
        w.WriteStartObject("200");
        w.WriteString("description", "The context document.");
        JsonLdContent(w, required: ["@context"]);
        w.WriteEndObject();
        w.WriteStartObject("304");
        w.WriteString("description", "Not modified (ETag).");
        w.WriteEndObject();
        Problems(w);
        w.WriteEndObject();
        w.WriteEndObject();
        w.WriteEndObject();
    }

    /// <summary>200 of <c>GET /api/data/{entity}/{id}</c>: the JSON object, or with <c>Accept: application/ld+json</c> the JSON-LD node
    /// (<c>@context</c>, <c>@id</c>, <c>@type</c>, readable members).</summary>
    private static void ObjectGetResponses(Utf8JsonWriter w, string schema)
    {
        w.WriteStartObject("responses");
        w.WriteStartObject("200");
        w.WriteString("description", "The object (application/json), or its JSON-LD form when the request prefers application/ld+json.");
        w.WriteStartObject("content");
        w.WriteStartObject("application/json");
        w.WritePropertyName("schema");
        Ref(w, schema);
        w.WriteEndObject();
        JsonLdMedia(w, ["@context", "@id", "@type"]);
        w.WriteEndObject();
        w.WriteEndObject();
        Problems(w);
        w.WriteEndObject();
    }

    private static void JsonLdContent(Utf8JsonWriter w, string[] required)
    {
        w.WriteStartObject("content");
        JsonLdMedia(w, required);
        w.WriteEndObject();
    }

    private static void JsonLdMedia(Utf8JsonWriter w, string[] required)
    {
        w.WriteStartObject(JsonLd);
        w.WriteStartObject("schema");
        w.WriteString("type", "object");
        w.WriteStartArray("required");
        foreach (var r in required) w.WriteStringValue(r);
        w.WriteEndArray();
        w.WriteStartObject("properties");
        w.WriteStartObject("@context");
        w.WriteString("type", "object");
        w.WriteEndObject();
        if (required.Contains("@id"))
        {
            w.WriteStartObject("@id");
            w.WriteString("type", "string");
            w.WriteString("format", "iri");
            w.WriteEndObject();
            w.WriteStartObject("@type");
            w.WriteString("type", "string");
            w.WriteEndObject();
        }
        w.WriteEndObject();
        w.WriteBoolean("additionalProperties", true);
        w.WriteEndObject();
        w.WriteEndObject();
    }
}
