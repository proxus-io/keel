using System.Text.Json;
using DemoCenter.Module;
using Keel.AspNetCore;
using Keel.AspNetCore.Auth;

namespace DemoCenter.Host;

/// <summary>
/// Demo-only endpoints (RequestDelegates, Utf8JsonWriter: AOT-safe). <c>GET /api/demo/personas</c> lists the fixed personas;
/// <c>POST /api/demo/token/{persona}</c> mints a 60-minute dev token for one of them. Never mapped outside Development, and only
/// for the fixed persona list (no caller-chosen roles or tenants).
/// </summary>
internal static class DemoEndpoints
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(60);

    public static void Map(WebApplication app)
    {
        var auth = app.Services.GetRequiredService<KeelOptions>().Auth;
        if (!auth.DevTokensEnabled) return;
        app.MapGet("/api/demo/personas", WritePersonasAsync).AllowAnonymous();
        var operatorRole = app.Services.GetRequiredService<KeelOptions>().Users.OperatorRole;
        app.MapPost("/api/demo/token/{persona}", http => WriteTokenAsync(http, auth, operatorRole)).AllowAnonymous();
        DemoSemanticEndpoints.Map(app); // feature model.semantics: SHACL / SKOS / Turtle of the model
        DemoMailEndpoints.Map(app, app.Services.GetRequiredService<KeelOptions>()); // feature integration.schedules: the Development mailbox
    }

    private static async Task WritePersonasAsync(HttpContext http)
    {
        http.Response.ContentType = "application/json";
        await using var json = new Utf8JsonWriter(http.Response.Body);
        json.WriteStartArray();
        foreach (var p in DemoPersonas.All)
        {
            json.WriteStartObject();
            json.WriteString("id", p.Id);
            json.WriteString("name", p.Name);
            json.WriteString("description", p.Description);
            json.WriteString("userId", p.UserId);
            json.WriteString("tenantId", p.TenantId);
            json.WriteString("tenant", p.TenantId == DemoTenants.Acme ? "Acme" : "Globex");
            json.WriteStartArray("roles");
            foreach (var r in p.Roles) json.WriteStringValue(r);
            json.WriteEndArray();
            if (p.Locale is { } locale) json.WriteString("locale", locale);
            if (p.Zone is { } zone) json.WriteString("zone", zone);
            json.WriteEndObject();
        }
        json.WriteEndArray();
        await json.FlushAsync(http.RequestAborted);
    }

    /// <summary>The persona's demo email (recorded in the user directory from the token's <c>email</c> claim).</summary>
    public static string Email(Persona p) => p.Id + "@" + (p.TenantId == DemoTenants.Acme ? "acme" : "globex") + ".example";

    private static async Task WriteTokenAsync(HttpContext http, KeelAuthOptions auth, string? operatorRole)
    {
        var id = http.Request.RouteValues["persona"] as string;
        if (id is null || DemoPersonas.Find(id) is not { } persona)
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        var now = DateTimeOffset.UtcNow;
        var extra = new Dictionary<string, string> { ["email"] = Email(persona) };
        if (persona.Locale is { } locale) extra["locale"] = locale;
        if (persona.Zone is { } zone) extra["zoneinfo"] = zone;
        // The operator role lives only in the token (never a code-defined or database role).
        string[] roles = persona.Operator && operatorRole is not null ? [.. persona.Roles, operatorRole] : persona.Roles;
        var token = KeelDevTokens.Create(auth, persona.UserId, persona.TenantId, roles, persona.Name, Lifetime, now, extra);
        http.Response.ContentType = "application/json";
        http.Response.Headers.CacheControl = "no-store";
        await using var json = new Utf8JsonWriter(http.Response.Body);
        json.WriteStartObject();
        json.WriteString("token", token);
        json.WriteString("expiresAt", now + Lifetime);
        json.WriteEndObject();
        await json.FlushAsync(http.RequestAborted);
    }
}
