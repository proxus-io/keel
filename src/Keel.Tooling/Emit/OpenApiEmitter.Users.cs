using System.Text.Json;

namespace Keel.Tooling.Emit;

/// <summary>
/// User administration and the operator tenant view: <c>GET /api/me</c>, <c>GET /api/users</c>, <c>GET /api/users/lookup</c>,
/// <c>GET /api/users/{id}</c>, <c>GET /api/users/{id}/history</c>, <c>PUT /api/users/{id}/roles</c>,
/// <c>POST /api/users/{id}/deactivate|activate</c>, <c>GET /api/tenants</c>, <c>PATCH /api/tenants/{id}</c>.
/// </summary>
public static partial class OpenApiEmitter
{
    private static void UserPaths(Utf8JsonWriter w)
    {
        const string tag = "Users";
        w.WriteStartObject("/api/me");
        w.WriteStartObject("get");
        Operation(w, "getMe", "The caller: identity, email, roles with their source (token, database, both), the role source mode, whether "
            + "the caller may administer users and is a system operator. 404 when Keel:Users:Enabled is false.", tag);
        Responses(w, ("200", "Me", "The caller."));
        w.WriteEndObject();
        w.WriteEndObject();

        w.WriteStartObject("/api/users");
        w.WriteStartObject("get");
        Operation(w, "listUsers", "The tenant's users (administrators or AllowUserAdmin; emails included), searched by name or email, ordered by name.", tag);
        w.WriteStartArray("parameters");
        Parameter(w, "search", "query", "string", required: false);
        Parameter(w, "status", "query", "string", required: false);
        Parameter(w, "skip", "query", "integer", required: false);
        Parameter(w, "take", "query", "integer", required: false);
        w.WriteEndArray();
        Responses(w, ("200", "UserPage", "A page of users."), ("403", "ProblemDetails", "keel.forbidden.users"));
        w.WriteEndObject();
        w.WriteEndObject();

        w.WriteStartObject("/api/users/lookup");
        w.WriteStartObject("get");
        Operation(w, "lookupUsers", "Names of the tenant's users for user-reference members (every user of the tenant; never emails): by "
            + "comma-separated ids (any status, at most 100) or by search (active users).", tag);
        w.WriteStartArray("parameters");
        Parameter(w, "search", "query", "string", required: false);
        Parameter(w, "take", "query", "integer", required: false);
        Parameter(w, "ids", "query", "string", required: false);
        w.WriteEndArray();
        Responses(w, ("200", "UserLookup", "Matching users."));
        w.WriteEndObject();
        w.WriteEndObject();

        w.WriteStartObject("/api/users/{id}");
        IdParameter(w);
        w.WriteStartObject("get");
        Operation(w, "getUser", "One user of the tenant with the assignable roles and what the caller may change (404 for other tenants' users).", tag);
        Responses(w, ("200", "UserDetail", "The user."), ("404", "ProblemDetails", "Not a user of the tenant."));
        w.WriteEndObject();
        w.WriteEndObject();

        w.WriteStartObject("/api/users/{id}/history");
        IdParameter(w);
        w.WriteStartObject("get");
        Operation(w, "getUserHistory", "Audited role and status changes of the user (Keel.User), newest first.", tag);
        Responses(w, ("200", "UserHistory", "The changes."));
        w.WriteEndObject();
        w.WriteEndObject();

        w.WriteStartObject("/api/users/{id}/roles");
        IdParameter(w);
        w.WriteStartObject("put");
        Operation(w, "setUserRoles", "Replaces the user's database roles. Only Assignable() roles; administrative roles by administrators only; "
            + "non-administrators grant only roles they hold; never one's own roles; the tenant keeps an active administrator. If-Match: \"version\"; audited.", tag);
        Body(w, "UserRolesRequest");
        Responses(w, ("200", "UserDetail", "The user."), ("403", "ProblemDetails", "keel.users.self | notAssignable | escalation | protected"),
            ("409", "ProblemDetails", "keel.users.lastAdministrator | keel.users.roleSource | concurrency"));
        w.WriteEndObject();
        w.WriteEndObject();

        foreach (var (path, id, summary) in new[]
        {
            ("/api/users/{id}/deactivate", "deactivateUser", "Deactivates the user: every request with a valid token is then 403 keel.users.deactivated."),
            ("/api/users/{id}/activate", "activateUser", "Activates the user again."),
        })
        {
            w.WriteStartObject(path);
            IdParameter(w);
            w.WriteStartObject("post");
            Operation(w, id, summary + " Not oneself; administrators by administrators only; the tenant keeps an active administrator; audited.", tag);
            OptionalBody(w, "UserReasonRequest");
            Responses(w, ("200", "UserDetail", "The user."), ("409", "ProblemDetails", "keel.users.lastAdministrator | concurrency"));
            w.WriteEndObject();
            w.WriteEndObject();
        }

        w.WriteStartObject("/api/tenants");
        w.WriteStartObject("get");
        Operation(w, "listTenants", "Every tenant with user counts (system operators only, Keel:Users:OperatorRole in the token; 404 otherwise).", "Tenants");
        w.WriteStartArray("parameters");
        Parameter(w, "search", "query", "string", required: false);
        Parameter(w, "skip", "query", "integer", required: false);
        Parameter(w, "take", "query", "integer", required: false);
        w.WriteEndArray();
        Responses(w, ("200", "TenantPage", "A page of tenants."), ("404", "ProblemDetails", "Not an operator."));
        w.WriteEndObject();
        w.WriteEndObject();

        w.WriteStartObject("/api/tenants/{id}");
        IdParameter(w);
        w.WriteStartObject("patch");
        Operation(w, "updateTenant", "Renames or suspends a tenant (system operators only; audited in the tenant's chain).", "Tenants");
        Body(w, "TenantPatch");
        Responses(w, ("200", "Tenant", "The tenant."), ("404", "ProblemDetails", "Unknown tenant or not an operator."));
        w.WriteEndObject();
        w.WriteEndObject();
    }

    private static void IdParameter(Utf8JsonWriter w)
    {
        w.WriteStartArray("parameters");
        Parameter(w, "id", "path", "string", required: true, format: "uuid");
        w.WriteEndArray();
    }

    private static void OptionalBody(Utf8JsonWriter w, string schema)
    {
        w.WriteStartObject("requestBody");
        w.WriteBoolean("required", false);
        w.WriteStartObject("content");
        w.WriteStartObject("application/json");
        w.WriteStartObject("schema");
        w.WriteString("$ref", "#/components/schemas/" + schema);
        w.WriteEndObject();
        w.WriteEndObject();
        w.WriteEndObject();
        w.WriteEndObject();
    }

    internal static void UserSchemas(Utf8JsonWriter w)
    {
        const string roles = """{"type":"array","items":{"type":"string"}}""";
        Schema(w, "Me", """{"type":"object","required":["id","tenantId","name","email","roleSource","roles","effectiveRoles","canAdminUsers","operator","viewAs"],"properties":{"id":{"type":"string","format":"uuid"},"tenantId":{"type":"string","format":"uuid"},"name":{"type":"string"},"email":{"type":["string","null"]},"roleSource":{"type":"string","enum":["token","database","union"]},"roles":{"type":"array","items":{"type":"object","required":["name","source","known","administrative","effective"],"properties":{"name":{"type":"string"},"source":{"type":"string","enum":["token","database","both"]},"known":{"type":"boolean"},"administrative":{"type":"boolean"},"effective":{"type":"boolean"}}}},"effectiveRoles":""" + roles + ""","canAdminUsers":{"type":"boolean"},"operator":{"type":"boolean"},"viewAs":{"type":"boolean"}}}""");
        Schema(w, "UserSummary", """{"type":"object","required":["id","name","active","firstSeen","lastSeen","roles","tokenRoles","effectiveRoles","administrative"],"properties":{"id":{"type":"string","format":"uuid"},"name":{"type":["string","null"]},"email":{"type":["string","null"]},"active":{"type":"boolean"},"firstSeen":{"type":"string","format":"date-time"},"lastSeen":{"type":"string","format":"date-time"},"roles":""" + roles + ""","tokenRoles":""" + roles + ""","effectiveRoles":""" + roles + ""","administrative":{"type":"boolean"}}}""");
        Schema(w, "UserPage", """{"type":"object","required":["items","total","skip","take"],"properties":{"items":{"type":"array","items":{"$ref":"#/components/schemas/UserSummary"}},"total":{"type":"integer"},"skip":{"type":"integer"},"take":{"type":"integer"}}}""");
        Schema(w, "UserDetail", """{"allOf":[{"$ref":"#/components/schemas/UserSummary"},{"type":"object","required":["version","self","canEdit","canChangeStatus","editReason","roleSource","assignable"],"properties":{"version":{"type":"integer"},"self":{"type":"boolean"},"canEdit":{"type":"boolean"},"canChangeStatus":{"type":"boolean"},"editReason":{"type":["string","null"]},"roleSource":{"type":"string","enum":["token","database","union"]},"assignable":{"type":"array","items":{"type":"object","required":["name","administrative","assigned","canChange","reason"],"properties":{"name":{"type":"string"},"administrative":{"type":"boolean"},"assigned":{"type":"boolean"},"canChange":{"type":"boolean"},"reason":{"type":["string","null"]}}}}}}]}""");
        Schema(w, "UserLookup", """{"type":"object","required":["items"],"properties":{"items":{"type":"array","items":{"type":"object","required":["id","name","active"],"properties":{"id":{"type":"string","format":"uuid"},"name":{"type":["string","null"]},"active":{"type":"boolean"}}}}}}""");
        Schema(w, "UserHistory", """{"type":"object","required":["items"],"properties":{"items":{"type":"array","items":{"type":"object","required":["at","userId","userName","op","reason","changes"],"properties":{"at":{"type":"string","format":"date-time"},"userId":{"type":"string","format":"uuid"},"userName":{"type":"string"},"op":{"type":"string"},"reason":{"type":["string","null"]},"changes":{"type":"array","items":{"type":"object","properties":{"m":{"type":"string"},"o":{},"n":{}}}}}}}}}""");
        Schema(w, "UserRolesRequest", """{"type":"object","additionalProperties":false,"required":["roles"],"properties":{"roles":{"type":"array","maxItems":64,"items":{"type":"string","minLength":1,"maxLength":128}},"reason":{"type":["string","null"],"maxLength":500}}}""");
        Schema(w, "UserReasonRequest", """{"type":"object","additionalProperties":false,"properties":{"reason":{"type":["string","null"],"maxLength":500}}}""");
        Schema(w, "Tenant", """{"type":"object","required":["id","displayName","createdAt","userCount","activeUserCount","suspended","version"],"properties":{"id":{"type":"string","format":"uuid"},"displayName":{"type":["string","null"]},"createdAt":{"type":"string","format":"date-time"},"userCount":{"type":"integer"},"activeUserCount":{"type":"integer"},"suspended":{"type":"boolean"},"version":{"type":"integer"}}}""");
        Schema(w, "TenantPage", """{"type":"object","required":["items","total","skip","take"],"properties":{"items":{"type":"array","items":{"$ref":"#/components/schemas/Tenant"}},"total":{"type":"integer"},"skip":{"type":"integer"},"take":{"type":"integer"}}}""");
        Schema(w, "TenantPatch", """{"type":"object","additionalProperties":false,"properties":{"displayName":{"type":["string","null"],"maxLength":100},"suspended":{"type":"boolean"},"reason":{"type":["string","null"],"maxLength":500}}}""");
    }
}
