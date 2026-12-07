using System.Text.Json;

namespace Keel.Tooling.Emit;

/// <summary>Tenant branding: <c>GET|PUT|DELETE /api/branding</c> and <c>GET|PUT|DELETE /api/branding/assets/{slot}</c>.</summary>
public static partial class OpenApiEmitter
{
    private static void BrandingPaths(Utf8JsonWriter w)
    {
        const string tag = "Branding";
        w.WriteStartObject("/api/branding");
        w.WriteStartObject("get");
        Operation(w, "getBranding",
            "The caller's tenant branding (version 0 = nothing stored) and whether the caller may change it. ETag bound to the tenant, "
            + "Cache-Control: private, no-cache. 404 when Keel:Branding:Enabled is false.", tag);
        Responses(w, ("200", "Branding", "The branding."), ("304", null, "Not modified (ETag)."));
        w.WriteEndObject();
        w.WriteStartObject("put");
        Operation(w, "saveBranding",
            "Replaces the tokens (validated allow-lists, never CSS). Administrators or AllowBranding; audited as Keel.Branding. "
            + "If-Match: \"version\" makes it optimistic (409 on a lost update).", tag);
        Body(w, "BrandingTokens");
        Responses(w, ("200", "Branding", "The saved branding."), ("409", "ProblemDetails", "The branding changed since that version."));
        w.WriteEndObject();
        w.WriteStartObject("delete");
        Operation(w, "resetBranding", "Removes every token and image of the tenant (administrators or AllowBranding; audited).", tag);
        Responses(w, ("200", "Branding", "The default branding."), ("409", "ProblemDetails", "The branding changed since that version."));
        w.WriteEndObject();
        w.WriteEndObject();

        w.WriteStartObject("/api/branding/assets/{slot}");
        w.WriteStartArray("parameters");
        w.WriteStartObject();
        w.WriteString("name", "slot");
        w.WriteString("in", "path");
        w.WriteBoolean("required", true);
        w.WriteStartObject("schema");
        w.WriteString("type", "string");
        w.WriteStartArray("enum");
        w.WriteStringValue("logoLight");
        w.WriteStringValue("logoDark");
        w.WriteStringValue("favicon");
        w.WriteEndArray();
        w.WriteEndObject();
        w.WriteEndObject();
        w.WriteEndArray();
        w.WriteStartObject("get");
        Operation(w, "getBrandingImage",
            "The image bytes (inline, nosniff, sandboxing CSP, same-origin CORP). Cached immutably only with ?v=<sha256> of the current image.", tag);
        w.WriteStartArray("parameters");
        Parameter(w, "v", "query", "string", required: false);
        w.WriteEndArray();
        BinaryResponse(w, "image/png, image/jpeg or image/webp.");
        w.WriteEndObject();
        w.WriteStartObject("put");
        Operation(w, "saveBrandingImage",
            "Stores an image (raw body, at most Keel:Branding:MaxImageBytes). The bytes must be PNG, JPEG or WebP; SVG and anything else is 400 "
            + "keel.branding.image. Administrators or AllowBranding; audited with the SHA-256 hashes.", tag);
        w.WriteStartObject("requestBody");
        w.WriteBoolean("required", true);
        w.WriteStartObject("content");
        w.WriteStartObject("application/octet-stream");
        w.WriteStartObject("schema");
        w.WriteString("type", "string");
        w.WriteString("format", "binary");
        w.WriteEndObject();
        w.WriteEndObject();
        w.WriteEndObject();
        w.WriteEndObject();
        Responses(w, ("200", "Branding", "The branding with the new image."), ("413", "ProblemDetails", "The image is too large."));
        w.WriteEndObject();
        w.WriteStartObject("delete");
        Operation(w, "deleteBrandingImage", "Removes the image (404 when there is none; administrators or AllowBranding; audited).", tag);
        Responses(w, ("200", "Branding", "The branding without the image."));
        w.WriteEndObject();
        w.WriteEndObject();
    }

    internal static void BrandingSchemas(Utf8JsonWriter w)
    {
        Schema(w, "BrandingTokens", """{"type":"object","additionalProperties":false,"properties":{"appName":{"type":["string","null"],"maxLength":60},"primaryColor":{"type":["string","null"],"pattern":"^#[0-9a-fA-F]{6}$"},"radius":{"type":["string","null"],"enum":["xs","sm","md","lg","xl",null]},"font":{"type":["string","null"],"enum":["system","inter","humanist","geometric","neo-grotesque","rounded","monospace",null]},"theme":{"type":["string","null"],"pattern":"^[a-z][a-z0-9-]{0,39}$"}}}""");
        Schema(w, "BrandingImage", """{"type":["object","null"],"required":["contentType","sha256","size"],"properties":{"contentType":{"type":"string","enum":["image/png","image/jpeg","image/webp"]},"sha256":{"type":"string"},"size":{"type":"integer"}}}""");
        Schema(w, "Branding", """{"type":"object","required":["appName","primaryColor","radius","font","theme","logoLight","logoDark","favicon","version","canEdit"],"properties":{"appName":{"type":["string","null"]},"primaryColor":{"type":["string","null"]},"radius":{"type":["string","null"]},"font":{"type":["string","null"]},"theme":{"type":["string","null"]},"logoLight":{"$ref":"#/components/schemas/BrandingImage"},"logoDark":{"$ref":"#/components/schemas/BrandingImage"},"favicon":{"$ref":"#/components/schemas/BrandingImage"},"version":{"type":"integer","description":"0 = nothing stored; send as If-Match."},"canEdit":{"type":"boolean"}}}""");
    }
}
