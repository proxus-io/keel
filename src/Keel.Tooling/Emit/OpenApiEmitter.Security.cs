using System.Text.Json;

namespace Keel.Tooling.Emit;

/// <summary>Administrative security tools: <c>POST /api/security/explain</c>, <c>GET /api/security/matrix</c>, <c>POST /api/security/view-as</c>.</summary>
public static partial class OpenApiEmitter
{
    private static void SecurityPaths(Utf8JsonWriter w)
    {
        const string tag = "Security";
        w.WriteStartObject("/api/security/explain");
        w.WriteStartObject("post");
        Operation(w, "explainPermission",
            "Why a role set may or may not do an operation on an entity: decision (deny wins), role contributions, merged criteria, the "
            + "displayed SQL with labelled parameters (never values), the RLS note, and optionally one object's flags, a member and an action. "
            + "Administrators only; everyone else gets the same 403.", tag);
        Body(w, "ExplainRequest");
        Responses(w, ("200", "ExplainResponse", "The explanation."));
        w.WriteEndObject();
        w.WriteEndObject();

        w.WriteStartObject("/api/security/matrix");
        w.WriteStartObject("get");
        Operation(w, "getSecurityMatrix", "The role × entity permission matrix (administrators; ETag, Cache-Control: private, no-cache).", tag);
        w.WriteStartArray("parameters");
        Parameter(w, "combine", "query", "string", required: false);
        w.WriteEndArray();
        Responses(w, ("200", "SecurityMatrix", "The matrix (with a merged row per entity when combine lists roles)."), ("304", null, "Not modified (ETag)."));
        w.WriteEndObject();
        w.WriteEndObject();

        w.WriteStartObject("/api/security/view-as");
        w.WriteStartObject("post");
        Operation(w, "startViewAs",
            "Starts an audited, read-only \"view as\" (≤ 30 min): send the token as X-Keel-View-As. Only read operations are allowed under it. "
            + "Administrators only; 404 when Keel:Security:ViewAsKey is not configured.", tag);
        Body(w, "ViewAsRequest");
        Responses(w, ("200", "ViewAsToken", "The token."));
        w.WriteEndObject();
        w.WriteEndObject();
    }

    internal static void SecuritySchemas(Utf8JsonWriter w)
    {
        Schema(w, "ExplainRequest", """{"type":"object","additionalProperties":false,"required":["roles","entityId","operation"],"properties":{"roles":{"type":"array","maxItems":32,"items":{"type":"string","minLength":1,"maxLength":128}},"userId":{"type":["string","null"],"format":"uuid","description":"Bound to currentUserId in object criteria."},"entityId":{"type":"string"},"operation":{"type":"string","enum":["read","write","create","delete","navigate","execute","history","export"]},"objectId":{"type":["string","null"],"format":"uuid"},"member":{"type":["string","null"]},"actionId":{"type":["string","null"],"description":"Required for execute."}}}""");
        Schema(w, "ExplainDecision", """{"type":"object","required":["result","code","roles","detail"],"properties":{"result":{"type":"string","enum":["allowed","conditional","denied"]},"code":{"type":"string"},"roles":{"type":"array","items":{"type":"string"}},"detail":{"type":"string"}}}""");
        Schema(w, "ExplainResponse", """{"type":"object","required":["roles","administrative","entity","operation","decision","contributions","merged","rls","object","member","action"],"properties":{"roles":{"type":"object","properties":{"known":{"type":"array","items":{"type":"string"}},"unknown":{"type":"array","items":{"type":"string"}}}},"administrative":{"type":"boolean"},"entity":{"type":"object","properties":{"id":{"type":"string"},"caption":{"type":"string"},"kind":{"type":"string"}}},"operation":{"type":"string"},"decision":{"$ref":"#/components/schemas/ExplainDecision"},"contributions":{"type":"array","items":{"type":"object","properties":{"role":{"type":"string"},"administrative":{"type":"boolean"},"policy":{"type":"string"},"policyGrants":{"type":"array","items":{"type":"string"}},"typeAllow":{"type":"array","items":{"type":"string"}},"typeDeny":{"type":"array","items":{"type":"string"}},"objectRules":{"type":"array","items":{"type":"object","properties":{"index":{"type":"integer"},"deny":{"type":"boolean"},"operations":{"type":"array","items":{"type":"string"}},"criteria":{}}}},"memberRules":{"type":"array","items":{"type":"object","properties":{"deny":{"type":"boolean"},"operations":{"type":"array","items":{"type":"string"}},"members":{"type":"array","items":{"type":"string"}}}}},"action":{"type":["object","null"]}}}},"merged":{"type":["object","null"],"properties":{"criteria":{},"sql":{"type":["string","null"]},"parameters":{"type":"array","items":{"type":"object","properties":{"name":{"type":"string"},"type":{"type":"string"},"source":{"type":"string"}}}}}},"rls":{"type":["object","null"]},"object":{"type":["object","null"],"properties":{"found":{"type":"boolean"},"readable":{"type":"boolean"},"writable":{"type":"boolean"},"deletable":{"type":"boolean"},"rules":{"type":"array","items":{"type":"object","properties":{"role":{"type":"string"},"index":{"type":"integer"},"matches":{"type":"boolean"}}}},"targetCriteria":{"type":["boolean","null"]}}},"member":{"type":["object","null"],"properties":{"name":{"type":"string"},"readable":{"type":"boolean"},"writable":{"type":"boolean"},"reasons":{"type":"array","items":{"type":"string"}}}},"action":{"type":["object","null"]}}}""");
        Schema(w, "SecurityMatrixCell", """{"type":"object","required":["role","entity","read","write","create","delete","navigate","history","export","memberDenies","deniedActions"],"properties":{"role":{"type":"string"},"entity":{"type":"string"},"read":{"type":"string","enum":["allow","allowExcept","criteria","members","deny","none"]},"write":{"type":"string"},"create":{"type":"string"},"delete":{"type":"string"},"navigate":{"type":"string"},"history":{"type":"string","enum":["allow","deny","none","na"]},"export":{"type":"string"},"memberDenies":{"type":"array","items":{"type":"string"}},"deniedActions":{"type":"array","items":{"type":"string"}}}}""");
        Schema(w, "SecurityMatrix", """{"type":"object","required":["roles","entities","cells","combined"],"properties":{"roles":{"type":"array","items":{"type":"string"}},"entities":{"type":"array","items":{"type":"object","properties":{"id":{"type":"string"},"caption":{"type":"string"},"kind":{"type":"string"}}}},"cells":{"type":"array","items":{"$ref":"#/components/schemas/SecurityMatrixCell"}},"combined":{"type":["object","null"],"properties":{"roles":{"type":"array","items":{"type":"string"}},"unknown":{"type":"array","items":{"type":"string"}},"cells":{"type":"array","items":{"$ref":"#/components/schemas/SecurityMatrixCell"}}}}}}""");
        Schema(w, "ViewAsRequest", """{"type":"object","additionalProperties":false,"required":["roles","reason"],"properties":{"roles":{"type":"array","minItems":1,"maxItems":32,"items":{"type":"string"}},"userId":{"type":["string","null"],"format":"uuid"},"userName":{"type":["string","null"],"maxLength":200},"reason":{"type":"string","minLength":1,"maxLength":500}}}""");
        Schema(w, "ViewAsToken", """{"type":"object","required":["token","expiresAt","roles","userId"],"properties":{"token":{"type":"string","description":"Send as the X-Keel-View-As header."},"expiresAt":{"type":"string","format":"date-time"},"roles":{"type":"array","items":{"type":"string"}},"userId":{"type":["string","null"],"format":"uuid"}}}""");
    }

    private static void Schema(Utf8JsonWriter w, string name, string json)
    {
        w.WritePropertyName(name);
        using var doc = JsonDocument.Parse(json);
        doc.RootElement.WriteTo(w);
    }
}
