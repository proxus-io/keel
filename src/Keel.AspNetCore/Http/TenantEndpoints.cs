using Keel.AspNetCore.Users;
using Keel.Data.Postgres;
using Keel.Data.Postgres.Users;
using Keel.Runtime;
using Keel.Runtime.Users;
using Keel.Security;

namespace Keel.AspNetCore.Http;

/// <summary>
/// The system operator's tenant view (<c>Keel:Users:OperatorRole</c>): <c>GET /api/tenants?search=&amp;skip=&amp;take=</c> lists every tenant
/// (display name, first seen, user counts, suspension) and <c>PATCH /api/tenants/{id}</c> <c>{"displayName"?,"suspended"?,"reason"?}</c>
/// renames or suspends one (a suspended tenant's users get 403 <c>keel.tenants.suspended</c>). Only callers whose token carries the operator
/// role (never a database role, never under view-as) reach them; everybody else — tenant administrators included — gets 404, as does every
/// caller when no operator role is configured. Changes are audited (<c>Keel.Tenant</c>) in the target tenant's chain.
/// </summary>
internal static class TenantEndpoints
{
    /// <summary>Does the caller's token carry the configured operator role (and is it not a view-as request)?</summary>
    public static bool IsOperator(KeelCall call) =>
        call.Runtime.UsersActive && call.ViewAs is null && call.Runtime.Options.Users.OperatorRole is { } role
        && call.Caller is { } caller && caller.TokenRoles.Contains(role, StringComparer.Ordinal);

    public static async Task ListAsync(KeelCall call)
    {
        RequireOperator(call);
        var query = call.Http.Request.Query;
        var skip = UserEndpoints.Int(query["skip"].ToString(), 0, "skip");
        var take = Math.Min(UserEndpoints.Int(query["take"].ToString(), UserEndpoints.DefaultTake, "take"), PgTenantStore.MaxTake);
        var (items, total) = await new PgTenantStore(call.Runtime.Postgres.DataSource)
            .ListAsync(call.User.UserId, UserEndpoints.Search(query["search"].ToString()), skip, take, call.Aborted);
        await using var response = new JsonResponse();
        var w = response.Writer;
        w.WriteStartObject();
        w.WriteStartArray("items");
        foreach (var tenant in items) UserJson.WriteTenant(w, tenant);
        w.WriteEndArray();
        w.WriteNumber("total", total);
        w.WriteNumber("skip", skip);
        w.WriteNumber("take", take);
        w.WriteEndObject();
        UserEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    public static async Task PatchAsync(KeelCall call)
    {
        RequireOperator(call);
        var target = call.ObjectId();
        TenantPatch patch;
        using (var body = await RequestBody.ReadJsonAsync(call.Http, UsersJson.MaxBodyBytes)) patch = UsersJson.ParseTenantPatch(body.WrittenSpan, call.Text);
        var expected = call.IfMatchVersion();
        var runtime = call.Runtime;
        // The change runs in the target tenant (its RLS policy, its audit chain) with the operator as the acting user and no roles.
        var actor = new CurrentUser(call.User.UserId, target, call.User.UserName, []);
        TenantInfo result;
        await using (var session = KeelSession.Open(runtime.Postgres, actor, runtime.Security.For(actor), call.Context.Now, call.Http.RequestServices,
            runtime.Logger, call.Aborted))
        {
            session.AuditReason = patch.Reason ?? call.AuditReason();
            session.Text = call.Text;
            result = await PgTenantStore.UpdateAsync(session, patch, expected, call.Aborted);
            await session.CommitAsync(call.Aborted);
        }
        runtime.Users.InvalidateTenant(target);
        await using var response = new JsonResponse();
        UserJson.WriteTenant(response.Writer, result);
        UserEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    private static void RequireOperator(KeelCall call)
    {
        if (!IsOperator(call)) throw new KeelNotFoundException();
    }
}
