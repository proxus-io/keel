using System.Globalization;
using Keel.AspNetCore.Users;
using Keel.Data.Postgres.Users;
using Keel.Runtime;
using Keel.Runtime.I18n;
using Keel.Runtime.Users;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Keel.AspNetCore.Http;

/// <summary>
/// User administration (<c>Keel:Users:Enabled</c>; off ⇒ 404):
/// <list type="bullet">
/// <item><c>GET /api/me</c> (every caller, also under view-as): own identity, email, roles with their source, role source mode, whether the
/// caller may administer users and is a system operator.</item>
/// <item><c>GET /api/users/lookup?search=&amp;take=&amp;ids=</c> (every user of the tenant, also under view-as): id, name, active — never email,
/// never another tenant's users.</item>
/// <item><c>GET /api/users</c>, <c>GET /api/users/{id}</c>, <c>GET /api/users/{id}/history</c>, <c>PUT /api/users/{id}/roles</c>,
/// <c>POST /api/users/{id}/deactivate|activate</c>: administrators or <c>AllowUserAdmin</c> (no <c>DenyUserAdmin</c>), else 403
/// <c>keel.forbidden.users</c>; users of other tenants are 404 like unknown ids; changes follow <see cref="UserRoleRules"/>, take
/// <c>If-Match: "version"</c> and a reason (body <c>"reason"</c> or the audit reason header) and are audited (<c>Keel.User</c>).</item>
/// </list>
/// </summary>
internal static class UserEndpoints
{
    public const int DefaultTake = 50;
    public const int MaxSearchLength = 200;

    public static void Map(RouteGroupBuilder api)
    {
        api.MapGet("/me", KeelHandler.Wrap("me", MeAsync));
        api.MapGet("/users", KeelHandler.Wrap("users.list", ListAsync));
        api.MapGet("/users/lookup", KeelHandler.Wrap("users.lookup", LookupAsync));
        api.MapGet("/users/{id}", KeelHandler.Wrap("users.get", GetAsync));
        api.MapGet("/users/{id}/history", KeelHandler.Wrap("users.history", HistoryAsync));
        api.MapPut("/users/{id}/roles", KeelHandler.Wrap("users.roles", PutRolesAsync));
        api.MapPost("/users/{id}/deactivate", KeelHandler.Wrap("users.deactivate", call => SetActiveAsync(call, false)));
        api.MapPost("/users/{id}/activate", KeelHandler.Wrap("users.activate", call => SetActiveAsync(call, true)));
        api.MapGet("/tenants", KeelHandler.Wrap("tenants.list", TenantEndpoints.ListAsync));
        api.MapMethods("/tenants/{id}", [HttpMethods.Patch], KeelHandler.Wrap("tenants.update", TenantEndpoints.PatchAsync));
    }

    public static async Task MeAsync(KeelCall call)
    {
        var caller = Require(call);
        var mode = call.Runtime.Options.Users.RoleSource;
        var viewAs = call.ViewAs is not null;
        var token = viewAs ? call.User.Roles : caller.TokenRoles;
        var database = viewAs ? [] : caller.DatabaseRoles;
        await using var response = new JsonResponse();
        var w = response.Writer;
        w.WriteStartObject();
        w.WriteString("id", call.User.UserId);
        w.WriteString("tenantId", call.User.TenantId);
        w.WriteString("name", call.User.UserName);
        UserJson.Nullable(w, "email", viewAs ? null : caller.Email);
        w.WriteString("roleSource", UserJson.Source(mode));
        w.WriteStartArray("roles");
        var effective = call.User.Roles;
        foreach (var role in token.Concat(database).Distinct(StringComparer.Ordinal))
        {
            var definition = call.Runtime.Security.FindRole(role);
            if (definition is null && !effective.Contains(role, StringComparer.Ordinal)) continue; // e.g. the operator role: not a tenant role
            var inToken = token.Contains(role, StringComparer.Ordinal);
            var inDatabase = database.Contains(role, StringComparer.Ordinal);
            w.WriteStartObject();
            w.WriteString("name", role);
            w.WriteString("source", inToken && inDatabase ? "both" : inToken ? "token" : "database");
            w.WriteBoolean("known", definition is not null);
            w.WriteBoolean("administrative", definition?.IsAdministrative == true);
            w.WriteBoolean("effective", effective.Contains(role, StringComparer.Ordinal));
            w.WriteEndObject();
        }
        w.WriteEndArray();
        UserJson.Strings(w, "effectiveRoles", effective);
        w.WriteBoolean("canAdminUsers", !viewAs && call.Permissions.CanAdminUsers);
        w.WriteBoolean("operator", !viewAs && TenantEndpoints.IsOperator(call));
        w.WriteBoolean("viewAs", viewAs);
        w.WriteEndObject();
        NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    public static async Task LookupAsync(KeelCall call)
    {
        Require(call);
        var query = call.Http.Request.Query;
        var search = Search(query["search"].ToString());
        var take = Int(query["take"].ToString(), 20, "take");
        List<Guid>? ids = null;
        if (query["ids"] is { Count: > 0 } raw)
        {
            ids = [];
            foreach (var part in string.Join(',', raw.ToArray()).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!Guid.TryParse(part, out var id)) throw new KeelQueryException("'ids' must be user ids.") { Field = "ids" };
                if (ids.Count >= PgUserDirectory.MaxLookupIds) throw new KeelQueryException($"At most {PgUserDirectory.MaxLookupIds} ids.") { Field = "ids" };
                if (!ids.Contains(id)) ids.Add(id);
            }
        }
        var items = ids is { Count: 0 } ? [] : await new PgUserDirectory(call.Runtime.Postgres.DataSource)
            .LookupAsync(call.Context, search, ids, take, call.Aborted);
        await using var response = new JsonResponse();
        var w = response.Writer;
        w.WriteStartObject();
        w.WriteStartArray("items");
        foreach (var item in items)
        {
            w.WriteStartObject();
            w.WriteString("id", item.Id);
            UserJson.Nullable(w, "name", item.Name);
            w.WriteBoolean("active", item.Active);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
        NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    public static async Task ListAsync(KeelCall call)
    {
        RequireAdmin(call);
        var query = call.Http.Request.Query;
        var status = query["status"].ToString() switch
        {
            "" or "all" => UserStatusFilter.All,
            "active" => UserStatusFilter.Active,
            "inactive" => UserStatusFilter.Inactive,
            _ => throw new KeelQueryException("'status' must be active, inactive or all.") { Field = "status" },
        };
        var skip = Int(query["skip"].ToString(), 0, "skip");
        var take = Math.Min(Int(query["take"].ToString(), DefaultTake, "take"), PgUserStore.MaxTake);
        var (items, total) = await new PgUserStore(call.Runtime.Postgres.DataSource)
            .ListAsync(call.Context, Search(query["search"].ToString()), status, skip, take, call.Aborted);
        await using var response = new JsonResponse();
        var w = response.Writer;
        w.WriteStartObject();
        w.WriteStartArray("items");
        foreach (var user in items)
        {
            w.WriteStartObject();
            UserJson.WriteSummaryMembers(w, user, call.Runtime.Security, call.Runtime.Options.Users.RoleSource, includeEmail: true);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteNumber("total", total);
        w.WriteNumber("skip", skip);
        w.WriteNumber("take", take);
        w.WriteEndObject();
        NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    public static async Task GetAsync(KeelCall call)
    {
        RequireAdmin(call);
        await SendDetailAsync(call, call.ObjectId());
    }

    public static async Task HistoryAsync(KeelCall call)
    {
        RequireAdmin(call);
        var id = call.ObjectId();
        if (await new PgUserStore(call.Runtime.Postgres.DataSource).GetAsync(call.Context, id, call.Aborted) is null) throw new KeelNotFoundException();
        var rows = await call.Runtime.Postgres.ReadHistoryAsync(call.Context, PgUserStore.AuditEntity, id, null, 100, call.Aborted);
        await using var response = new JsonResponse();
        var w = response.Writer;
        w.WriteStartObject();
        w.WriteStartArray("items");
        foreach (var row in rows)
        {
            w.WriteStartObject();
            w.WriteString("at", row.At);
            w.WriteString("userId", row.UserId);
            w.WriteString("userName", row.UserName);
            w.WriteString("op", row.Op.ToString().ToLowerInvariant());
            UserJson.Nullable(w, "reason", row.Reason);
            w.WritePropertyName("changes");
            w.WriteRawValue(row.Changes);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
        NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    public static async Task PutRolesAsync(KeelCall call)
    {
        RequireAdmin(call);
        var id = call.ObjectId();
        IReadOnlyList<string> roles;
        string? reason;
        using (var body = await RequestBody.ReadJsonAsync(call.Http, UsersJson.MaxBodyBytes)) (roles, reason) = UsersJson.ParseRoles(body.WrittenSpan);
        var expected = call.IfMatchVersion();
        var runtime = call.Runtime;
        await using (var session = call.OpenSession())
        {
            session.AuditReason = reason ?? session.AuditReason;
            await PgUserStore.SetRolesAsync(session, runtime.Security, runtime.Options.Users.RoleSource, call.Permissions, id, roles, expected, call.Aborted);
            await session.CommitAsync(call.Aborted);
        }
        runtime.Users.Invalidate(call.User.TenantId, id);
        await SendDetailAsync(call, id);
    }

    private static async Task SetActiveAsync(KeelCall call, bool active)
    {
        RequireAdmin(call);
        var id = call.ObjectId();
        string? reason = null;
        var request = call.Http.Request;
        if (request.ContentLength > 0 || (request.ContentLength is null && request.ContentType is not null))
        {
            using var body = await RequestBody.ReadJsonAsync(call.Http, UsersJson.MaxBodyBytes);
            reason = UsersJson.ParseReason(body.WrittenSpan);
        }
        var expected = call.IfMatchVersion();
        var runtime = call.Runtime;
        await using (var session = call.OpenSession())
        {
            session.AuditReason = reason ?? session.AuditReason;
            await PgUserStore.SetActiveAsync(session, runtime.Security, runtime.Options.Users.RoleSource, call.Permissions, id, active, expected, call.Aborted);
            await session.CommitAsync(call.Aborted);
        }
        runtime.Users.Invalidate(call.User.TenantId, id);
        await SendDetailAsync(call, id);
    }

    private static async Task SendDetailAsync(KeelCall call, Guid id)
    {
        var user = await new PgUserStore(call.Runtime.Postgres.DataSource).GetAsync(call.Context, id, call.Aborted) ?? throw new KeelNotFoundException();
        await using var response = new JsonResponse();
        UserJson.WriteDetail(response.Writer, user, call.Runtime.Security, call.Runtime.Options.Users.RoleSource, call.User.UserId, call.Permissions);
        call.Http.Response.Headers.ETag = "\"" + user.Version.ToString(CultureInfo.InvariantCulture) + "\"";
        NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    /// <summary>404 when the directory is off; the resolved caller otherwise.</summary>
    internal static ResolvedCaller Require(KeelCall call) =>
        call.Runtime.UsersActive && call.Caller is { } caller ? caller : throw new KeelNotFoundException();

    private static void RequireAdmin(KeelCall call)
    {
        Require(call);
        if (!call.Permissions.CanAdminUsers) throw UserAdminException.Forbidden(UserMessageCodes.Forbidden);
    }

    internal static string? Search(string value)
    {
        var text = value.Trim();
        if (text.Length > MaxSearchLength) throw new KeelQueryException($"'search' exceeds {MaxSearchLength} characters.") { Field = "search" };
        if (!Keel.Runtime.Text.KeelText.IsStorable(text)) throw new KeelQueryException(Keel.Runtime.Text.KeelText.NotStorableMessage) { Field = "search" };
        return text.Length == 0 ? null : text;
    }

    internal static int Int(string value, int fallback, string name) => value.Length == 0
        ? fallback
        : int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n <= 100_000
            ? n : throw new KeelQueryException($"'{name}' must be a non-negative integer.") { Field = name };

    internal static void NoStore(HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.Vary = "Authorization, X-Keel-View-As";
    }
}
