using System.Text.Json;

namespace Keel.Tooling.Emit;

/// <summary>Layered settings: <c>GET /api/settings</c> and <c>PUT|DELETE /api/settings/user|tenant</c>.</summary>
public static partial class OpenApiEmitter
{
    private static void SettingsPaths(Utf8JsonWriter w)
    {
        const string tag = "Settings";
        w.WriteStartObject("/api/settings");
        w.WriteStartObject("get");
        Operation(w, "getSettings",
            "Every setting with its type, allowed values, built-in and app default, the organization value and lock, the caller's value and "
            + "the effective value with its source (locked organization value, else user ?? organization ?? app ?? default). Under view-as the "
            + "user layer is omitted. ETag bound to the tenant and user, Cache-Control: private, no-cache. 404 when Keel:Settings:Enabled is false.", tag);
        Responses(w, ("200", "SettingsDocument", "The settings."), ("304", null, "Not modified (ETag)."));
        w.WriteEndObject();
        w.WriteEndObject();

        w.WriteStartObject("/api/settings/user");
        w.WriteStartObject("put");
        Operation(w, "saveUserSettings",
            "Replaces the caller's preferences. Unknown keys, values outside the allow-list, organization-only keys and keys the organization "
            + "locked are 400 (errorCodes per key: keel.settings.unknown|choice|range|scope|locked). Optional If-Match: \"userVersion\".", tag);
        Body(w, "UserSettingsLayer");
        Responses(w, ("200", "SettingsDocument", "The settings after the change."), ("409", "ProblemDetails", "Changed since that version."));
        w.WriteEndObject();
        w.WriteStartObject("delete");
        Operation(w, "resetUserSettings", "Removes the caller's preferences (back to the organization and application defaults).", tag);
        Responses(w, ("200", "SettingsDocument", "The settings after the reset."));
        w.WriteEndObject();
        w.WriteEndObject();

        w.WriteStartObject("/api/settings/tenant");
        w.WriteStartObject("put");
        Operation(w, "saveTenantSettings",
            "Replaces the organization defaults and locks (administrators or AllowSettings, else 403 keel.forbidden.settings; audited as "
            + "Keel.Settings). If-Match: \"tenantVersion\" makes it optimistic (409 on a lost update).", tag);
        Body(w, "TenantSettingsLayer");
        Responses(w, ("200", "SettingsDocument", "The settings after the change."), ("409", "ProblemDetails", "Changed since that version."));
        w.WriteEndObject();
        w.WriteStartObject("delete");
        Operation(w, "resetTenantSettings", "Removes the organization defaults and locks (administrators or AllowSettings; audited).", tag);
        Responses(w, ("200", "SettingsDocument", "The settings after the reset."), ("409", "ProblemDetails", "Changed since that version."));
        w.WriteEndObject();
        w.WriteEndObject();
    }

    internal static void SettingsSchemas(Utf8JsonWriter w)
    {
        const string value = """{"type":["string","integer","boolean","null"]}""";
        Schema(w, "SettingValues", """{"type":"object","maxProperties":200,"description":"Setting key → value (string token, integer or boolean); null = not set.","additionalProperties":""" + value + "}");
        Schema(w, "UserSettingsLayer", """{"type":"object","additionalProperties":false,"properties":{"values":{"$ref":"#/components/schemas/SettingValues"}}}""");
        Schema(w, "TenantSettingsLayer", """{"type":"object","additionalProperties":false,"properties":{"values":{"$ref":"#/components/schemas/SettingValues"},"locked":{"type":"array","maxItems":200,"uniqueItems":true,"items":{"type":"string"}}}}""");
        Schema(w, "SettingEntry", """{"type":"object","required":["key","type","default","app","scopes","group","caption","tenant","locked","user","value","source"],"properties":{"key":{"type":"string"},"type":{"type":"string","enum":["choice","token","int","bool","timeZone","locale"]},"choices":{"type":"array","items":{"type":"string"}},"min":{"type":"integer"},"max":{"type":"integer"},"default":""" + value + ""","app":""" + value + ""","scopes":{"type":"array","items":{"type":"string","enum":["tenant","user"]}},"group":{"type":"string"},"caption":{"type":"string"},"tenant":""" + value + ""","locked":{"type":"boolean"},"user":""" + value + ""","value":""" + value + ""","source":{"type":"string","enum":["default","app","tenant","user"]}}}""");
        Schema(w, "SettingsDocument", """{"type":"object","required":["settings","tenantVersion","userVersion","canEditTenant","canEditUser"],"properties":{"settings":{"type":"array","items":{"$ref":"#/components/schemas/SettingEntry"}},"tenantVersion":{"type":"integer","description":"0 = nothing stored; send as If-Match."},"userVersion":{"type":["integer","null"]},"canEditTenant":{"type":"boolean"},"canEditUser":{"type":"boolean"}}}""");
    }
}
