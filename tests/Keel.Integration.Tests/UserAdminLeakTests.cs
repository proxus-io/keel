using System.Net.Http.Headers;
using System.Text;
using Keel.AspNetCore.Auth;

namespace Keel.Integration.Tests;

/// <summary>
/// User administration and the operator tenant view never leak or escalate (host: <c>Keel:Users:RoleSource</c> = union, operator role
/// <see cref="KeelStack.OperatorRole"/>): other tenants' users are invisible (404 identical to an unknown id, lookups empty, RLS on the
/// table), only user administrators read emails or change anything, nobody elevates themselves or grants roles beyond the rules, a
/// deactivated user or a suspended tenant is refused with a valid token, the tenant endpoints exist for token operators only, and view-as
/// stays read-only.
/// </summary>
public sealed class UserAdminLeakTests(KeelStack stack)
{
    private HttpClient Named(Guid tenant, Guid user, string name, string? email, params string[] roles)
    {
        var client = stack.Factory.CreateClient();
        var extra = email is null ? null : new Dictionary<string, string> { ["email"] = email };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            KeelDevTokens.Create(stack.Auth, user, tenant, roles, name, extraClaims: extra));
        return client;
    }

    private static Task<HttpResponseMessage> PutRoles(HttpClient client, Guid user, string rolesJson, string? reason = null) =>
        client.PutAsync($"/api/users/{user}/roles", new StringContent(
            $$"""{"roles":{{rolesJson}}{{(reason is null ? "" : $",\"reason\":\"{reason}\"")}}}""", Encoding.UTF8, "application/json"));

    private static async Task<string?> Code(HttpResponseMessage response, HttpStatusCode expected)
    {
        var json = await response.Json(expected);
        return json.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    /// <summary>Registers a user in the directory (first request) and returns its client.</summary>
    private async Task<HttpClient> Seen(Guid tenant, Guid user, string name, string? email, params string[] roles)
    {
        var client = Named(tenant, user, name, email, roles);
        await (await client.GetAsync("/api/me")).Json();
        return client;
    }

    [Fact]
    public async Task OtherTenantsUsers_AreInvisible_And404LikeUnknownIds()
    {
        var a = new Tenant(stack);
        var b = new Tenant(stack);
        var bUser = Guid.CreateVersion7();
        await Seen(b.Id, bUser, "Zeynep Zephyr", "zeynep@globex.example", SampleRoles.Viewer);
        var adminA = await Seen(a.Id, Guid.CreateVersion7(), "Ada Admin", null, SampleRoles.Administrator);

        var unknown = Guid.CreateVersion7();
        foreach (var path in new[] { "", "/history" })
        {
            var foreign = await (await adminA.GetAsync($"/api/users/{bUser}{path}")).Problem(HttpStatusCode.NotFound);
            Assert.Equal(await (await adminA.GetAsync($"/api/users/{unknown}{path}")).Problem(HttpStatusCode.NotFound), foreign);
        }
        Assert.Equal(HttpStatusCode.NotFound, (await PutRoles(adminA, bUser, """["Viewer"]""")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminA.PostAsync($"/api/users/{bUser}/deactivate", null)).StatusCode);

        Assert.Equal(0, (await (await adminA.GetAsync("/api/users?search=zephyr")).Json()).GetProperty("total").GetInt64());
        Assert.Equal(0, (await (await adminA.GetAsync("/api/users?search=globex.example")).Json()).GetProperty("total").GetInt64());
        Assert.Empty((await (await a.Manager.GetAsync("/api/users/lookup?search=zephyr")).Json()).GetProperty("items").EnumerateArray());
        Assert.Empty((await (await a.Manager.GetAsync($"/api/users/lookup?ids={bUser}")).Json()).GetProperty("items").EnumerateArray());

        // B's user is still active and unchanged.
        var adminB = await Seen(b.Id, Guid.CreateVersion7(), "Bea Admin", null, SampleRoles.Administrator);
        var seen = await (await adminB.GetAsync($"/api/users/{bUser}")).Json();
        Assert.Equal((true, 0), (seen.GetProperty("active").GetBoolean(), seen.GetProperty("roles").GetArrayLength()));
    }

    [Fact]
    public async Task Rls_HidesOtherTenantsDirectoryRows_AndTheOperatorFlagCannotWrite()
    {
        var a = new Tenant(stack);
        var b = new Tenant(stack);
        await Seen(a.Id, Guid.CreateVersion7(), "Rita Rls", null, SampleRoles.Viewer);
        await using var connection = new NpgsqlConnection(stack.AppConnectionString);
        await connection.OpenAsync();
        await using (var read = new NpgsqlCommand(
            $"SELECT set_config('app.tenant_id', '{b.Id}', false); SELECT count(*) FROM keel.users WHERE tenant_id = '{a.Id}'", connection))
        await using (var reader = await read.ExecuteReaderAsync())
        {
            await reader.NextResultAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal(0, reader.GetInt64(0));
        }
        // The operator policy only reads: no insert into another tenant even with the flag on.
        await using var insert = new NpgsqlCommand(
            $"SELECT set_config('app.tenant_id', '{b.Id}', false), set_config('app.operator', 'on', false); "
            + $"INSERT INTO keel.users (tenant_id, user_id) VALUES ('{a.Id}', '{Guid.CreateVersion7()}')", connection);
        var ex = await Assert.ThrowsAsync<PostgresException>(() => insert.ExecuteNonQueryAsync());
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState);
    }

    [Fact]
    public async Task OnlyUserAdministrators_ReadOrChange_AndEmailsStayWithThem()
    {
        var t = new Tenant(stack);
        var target = Guid.CreateVersion7();
        await Seen(t.Id, target, "Emre Email", "emre@acme.example", SampleRoles.Viewer);
        var denied = await Seen(t.Id, Guid.CreateVersion7(), "Deniz Denied", null, TestRoles.AdminNoUsers);

        foreach (var client in new[] { t.Manager, denied })
        {
            Assert.Equal("keel.forbidden.users", await Code(await client.GetAsync("/api/users"), HttpStatusCode.Forbidden));
            Assert.Equal("keel.forbidden.users", await Code(await client.GetAsync($"/api/users/{target}"), HttpStatusCode.Forbidden));
            Assert.Equal("keel.forbidden.users", await Code(await client.GetAsync($"/api/users/{target}/history"), HttpStatusCode.Forbidden));
            Assert.Equal("keel.forbidden.users", await Code(await PutRoles(client, target, """["Sales"]"""), HttpStatusCode.Forbidden));
            Assert.Equal("keel.forbidden.users", await Code(await client.PostAsync($"/api/users/{target}/deactivate", null), HttpStatusCode.Forbidden));
            Assert.False((await (await client.GetAsync("/api/meta")).Json()).TryGetProperty("users", out _));
            Assert.False((await (await client.GetAsync("/api/me")).Json()).GetProperty("canAdminUsers").GetBoolean());

            // The lookup works for every user of the tenant and never carries an email.
            var lookup = await (await client.GetAsync("/api/users/lookup?search=emre")).Json();
            var item = Assert.Single(lookup.GetProperty("items").EnumerateArray());
            Assert.False(item.TryGetProperty("email", out _));
            Assert.DoesNotContain("emre@acme.example", lookup.GetRawText(), StringComparison.Ordinal);
        }

        var userAdmin = await Seen(t.Id, Guid.CreateVersion7(), "Uma UserAdmin", null, TestRoles.UserAdmin, SampleRoles.Sales);
        var page = await (await userAdmin.GetAsync("/api/users?search=emre")).Json();
        Assert.Equal("emre@acme.example", Assert.Single(page.GetProperty("items").EnumerateArray()).GetProperty("email").GetString());
        Assert.True((await (await userAdmin.GetAsync("/api/me")).Json()).GetProperty("canAdminUsers").GetBoolean());
    }

    [Fact]
    public async Task NonAdministrativeUserAdmins_GrantOnlyRolesTheyHold_AndNeverTouchAdministrators()
    {
        var t = new Tenant(stack);
        var target = Guid.CreateVersion7();
        await Seen(t.Id, target, "Tuna Target", null, SampleRoles.Viewer);
        var adminId = Guid.CreateVersion7();
        var admin = await Seen(t.Id, adminId, "Ada Admin", null, SampleRoles.Administrator);
        var uaId = Guid.CreateVersion7();
        var userAdmin = await Seen(t.Id, uaId, "Uma UserAdmin", null, TestRoles.UserAdmin, SampleRoles.Sales);

        Assert.Equal("keel.users.escalation", await Code(await PutRoles(userAdmin, target, """["Manager"]"""), HttpStatusCode.Forbidden));
        Assert.Equal("keel.users.escalation", await Code(await PutRoles(userAdmin, target, """["Administrator"]"""), HttpStatusCode.Forbidden));
        Assert.Equal("keel.users.notAssignable", await Code(await PutRoles(userAdmin, target, $"[\"{TestRoles.UserAdmin}\"]"), HttpStatusCode.Forbidden));
        Assert.Equal("keel.users.notAssignable", await Code(await PutRoles(userAdmin, target, $"[\"{SampleRoles.TelemetryOperator}\"]"),
            HttpStatusCode.Forbidden));
        Assert.Equal("keel.users.notAssignable", await Code(await PutRoles(userAdmin, target, $"[\"{KeelStack.OperatorRole}\"]"), HttpStatusCode.Forbidden));
        Assert.Equal("keel.users.notAssignable", await Code(await PutRoles(userAdmin, target, """["NoSuchRole"]"""), HttpStatusCode.Forbidden));

        // A role the caller holds is fine; the audit names the actor.
        var granted = await (await PutRoles(userAdmin, target, """["Sales"]""", "covers sales")).Json();
        Assert.Equal(["Sales"], granted.GetProperty("roles").EnumerateArray().Select(r => r.GetString()));
        var history = await (await admin.GetAsync($"/api/users/{target}/history")).Json();
        var entry = Assert.Single(history.GetProperty("items").EnumerateArray());
        Assert.Equal((uaId, "covers sales"), (entry.GetProperty("userId").GetGuid(), entry.GetProperty("reason").GetString()));

        // Administrators are out of reach for a non-administrative user admin, as is the caller itself.
        Assert.Equal("keel.users.protected", await Code(await PutRoles(userAdmin, adminId, "[]"), HttpStatusCode.Forbidden));
        Assert.Equal("keel.users.protected", await Code(await userAdmin.PostAsync($"/api/users/{adminId}/deactivate", null), HttpStatusCode.Forbidden));
        Assert.Equal("keel.users.self", await Code(await PutRoles(userAdmin, uaId, """["Sales","Manager"]"""), HttpStatusCode.Forbidden));
        Assert.Equal("keel.users.self", await Code(await PutRoles(admin, adminId, """["Administrator"]"""), HttpStatusCode.Forbidden));

        // Administrators may grant administrative roles, never non-assignable ones.
        Assert.Equal("keel.users.notAssignable", await Code(await PutRoles(admin, target, $"[\"{SampleRoles.TelemetryOperator}\"]"),
            HttpStatusCode.Forbidden));
        await (await PutRoles(admin, target, """["Administrator"]""")).Json();
        Assert.Equal("keel.users.protected", await Code(await PutRoles(userAdmin, target, "[]"), HttpStatusCode.Forbidden));
    }

    [Fact]
    public async Task UnionRoles_ApplyOnTheNextRequest_AndDeactivationRefusesValidTokens()
    {
        var t = new Tenant(stack);
        var userId = Guid.CreateVersion7();
        var user = await Seen(t.Id, userId, "Nur Next", null, SampleRoles.Viewer);
        var admin = await Seen(t.Id, Guid.CreateVersion7(), "Ada Admin", null, SampleRoles.Administrator);
        var category = Http.DataUrl(Category.EntityId);

        Assert.Equal(HttpStatusCode.Forbidden, (await user.PostJson(category, """{"name":"before"}""")).StatusCode);
        await (await PutRoles(admin, userId, """["Manager"]""")).Json();
        await (await user.PostJson(category, """{"name":"granted"}""")).Json(HttpStatusCode.Created);
        var me = await (await user.GetAsync("/api/me")).Json();
        Assert.Contains("Manager", me.GetProperty("effectiveRoles").EnumerateArray().Select(r => r.GetString()));
        await (await PutRoles(admin, userId, "[]")).Json();
        Assert.Equal(HttpStatusCode.Forbidden, (await user.PostJson(category, """{"name":"revoked"}""")).StatusCode);

        await (await admin.PostAsync($"/api/users/{userId}/deactivate", null)).Json();
        foreach (var response in new[]
                 {
                     await user.PostJson(Http.QueryUrl(Category.EntityId), "{}"), await user.GetAsync("/api/meta"), await user.GetAsync("/api/me"),
                     await user.GetAsync("/api/users/lookup?search=a"),
                 })
            Assert.Equal("keel.users.deactivated", await Code(response, HttpStatusCode.Forbidden));
        // A fresh token (new name, new roles) does not revive the user: the directory flag wins.
        var fresh = Named(t.Id, userId, "Nur Renamed", null, SampleRoles.Administrator);
        Assert.Equal("keel.users.deactivated", await Code(await fresh.GetAsync("/api/users"), HttpStatusCode.Forbidden));
        await (await admin.PostAsync($"/api/users/{userId}/activate", null)).Json();
        await (await user.GetAsync("/api/me")).Json();
    }

    [Fact]
    public async Task TheLastActiveAdministrator_IsKept_EvenWhenTheCallersTokenStateIsStale()
    {
        var t = new Tenant(stack);
        var callerId = Guid.CreateVersion7();
        var caller = await Seen(t.Id, callerId, "Cem Caller", null, SampleRoles.Administrator);
        var otherId = Guid.CreateVersion7();
        await Seen(t.Id, otherId, "Oya Other", null, SampleRoles.Viewer);
        await (await PutRoles(caller, otherId, """["Administrator"]""")).Json();

        // The IdP dropped the caller's administrator role (the directory knows; its cached token still says administrator): the store
        // checks the remaining administrators in the database, not the caller's claim.
        await stack.AdminScalarAsync($"UPDATE keel.users SET token_roles = '[]'::jsonb WHERE tenant_id = '{t.Id}' AND user_id = '{callerId}'");
        Assert.Equal("keel.users.lastAdministrator", await Code(await PutRoles(caller, otherId, "[]"), HttpStatusCode.Conflict));
        Assert.Equal("keel.users.lastAdministrator", await Code(await caller.PostAsync($"/api/users/{otherId}/deactivate", null), HttpStatusCode.Conflict));
        var still = await (await caller.GetAsync($"/api/users/{otherId}")).Json();
        Assert.Equal((true, "Administrator"), (still.GetProperty("active").GetBoolean(), still.GetProperty("roles")[0].GetString()));
    }

    [Fact]
    public async Task TenantEndpoints_ExistForTokenOperatorsOnly_AndSuspensionRefusesTheTenant()
    {
        var t = new Tenant(stack);
        var tenantAdmin = await Seen(t.Id, Guid.CreateVersion7(), "Ada Admin", null, SampleRoles.Administrator);
        await (await t.Manager.GetAsync("/api/me")).Json();
        var patch = $"/api/tenants/{t.Id}";

        foreach (var client in new[] { tenantAdmin, t.Manager, stack.Admin })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/tenants")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.PatchJson(patch, """{"suspended":true}""")).StatusCode);
            Assert.False((await (await client.GetAsync("/api/me")).Json()).GetProperty("operator").GetBoolean());
        }

        var ops = new Tenant(stack);
        var op = await Seen(ops.Id, Guid.CreateVersion7(), "Oz Operator", null, KeelStack.OperatorRole, SampleRoles.Viewer);
        Assert.True((await (await op.GetAsync("/api/me")).Json()).GetProperty("operator").GetBoolean());
        var name = "Leak Co " + t.Id.ToString("N")[..8];
        var renamed = await (await op.PatchJson(patch, $$"""{"displayName":"{{name}}"}""")).Json();
        Assert.Equal((name, false), (renamed.GetProperty("displayName").GetString(), renamed.GetProperty("suspended").GetBoolean()));
        var listed = Assert.Single((await (await op.GetAsync("/api/tenants?search=" + Uri.EscapeDataString(name))).Json())
            .GetProperty("items").EnumerateArray());
        Assert.Equal((t.Id, 2L), (listed.GetProperty("id").GetGuid(), listed.GetProperty("userCount").GetInt64()));
        Assert.Equal(HttpStatusCode.NotFound, (await op.PatchJson($"/api/tenants/{Guid.CreateVersion7()}", """{"suspended":true}""")).StatusCode);

        await (await op.PatchJson(patch, """{"suspended":true,"reason":"unpaid"}""")).Json();
        Assert.Equal("keel.tenants.suspended", await Code(await t.Manager.GetAsync("/api/meta"), HttpStatusCode.Forbidden));
        Assert.Equal("keel.tenants.suspended", await Code(await tenantAdmin.GetAsync("/api/users"), HttpStatusCode.Forbidden));
        await (await stack.Admin.GetAsync("/api/meta")).Json(); // other tenants are unaffected
        await (await op.GetAsync("/api/meta")).Json();
        await (await op.PatchJson(patch, """{"suspended":false}""")).Json();
        await (await t.Manager.GetAsync("/api/meta")).Json();

        // The operator role is a token fact: it cannot be assigned in the database, and the operator is no tenant user administrator.
        Assert.Equal("keel.forbidden.users", await Code(await op.GetAsync("/api/users"), HttpStatusCode.Forbidden));
    }

    [Fact]
    public async Task ViewAs_ResolvesNames_ButNeverAdministersUsersOrTenants()
    {
        var t = new Tenant(stack);
        var target = Guid.CreateVersion7();
        await Seen(t.Id, target, "Vera ViewAs", null, SampleRoles.Viewer);
        var admin = await Seen(t.Id, Guid.CreateVersion7(), "Ada Admin", null, SampleRoles.Administrator, KeelStack.OperatorRole);
        var json = await (await admin.PostJson("/api/security/view-as", """{"roles":["Sales"],"reason":"user admin check"}""")).Json();
        var view = stack.Factory.CreateClient();
        view.DefaultRequestHeaders.Authorization = admin.DefaultRequestHeaders.Authorization;
        view.DefaultRequestHeaders.Add("X-Keel-View-As", json.GetProperty("token").GetString());

        Assert.Single((await (await view.GetAsync("/api/users/lookup?search=vera")).Json()).GetProperty("items").EnumerateArray());
        var me = await (await view.GetAsync("/api/me")).Json();
        Assert.Equal((false, false, true), (me.GetProperty("canAdminUsers").GetBoolean(), me.GetProperty("operator").GetBoolean(),
            me.GetProperty("viewAs").GetBoolean()));
        foreach (var response in new[]
                 {
                     await PutRoles(view, target, """["Sales"]"""), await view.PostAsync($"/api/users/{target}/deactivate", null),
                     await view.PostAsync($"/api/users/{target}/activate", null), await view.GetAsync("/api/users"),
                     await view.GetAsync("/api/tenants"), await view.PatchJson($"/api/tenants/{t.Id}", """{"suspended":true}"""),
                 })
            Assert.Equal("keel.viewAs.readOnly", await Code(response, HttpStatusCode.Forbidden));
        var after = await (await admin.GetAsync($"/api/users/{target}")).Json();
        Assert.Equal((true, 1L), (after.GetProperty("active").GetBoolean(), after.GetProperty("version").GetInt64()));
    }
}
