using System.Text;

namespace Keel.Integration.Tests;

/// <summary>
/// Settings never cross users or tenants: the user layer is selected by the token (no id in the URL) and protected by the owner RLS
/// policy; organization defaults stay in their tenant and need the capability (deny wins over administrative); view-as is read-only and
/// never shows the viewed user's preferences; unknown keys are rejected.
/// </summary>
public sealed class SettingsLeakTests(KeelStack stack)
{
    private static Task<HttpResponseMessage> Put(HttpClient client, string url, string json) =>
        client.PutAsync(url, new StringContent(json, Encoding.UTF8, "application/json"));

    private static async Task<JsonElement> Get(HttpClient client) => await (await client.GetAsync("/api/settings")).Json();

    private static JsonElement Entry(JsonElement doc, string key) =>
        doc.GetProperty("settings").EnumerateArray().Single(e => e.GetProperty("key").GetString() == key);

    [Fact]
    public async Task UserPreferences_AreVisibleToTheirOwnerOnly()
    {
        var t = new Tenant(stack);
        var alice = t.As(Guid.CreateVersion7(), SampleRoles.Manager);
        var bob = t.As(Guid.CreateVersion7(), SampleRoles.Manager);
        await (await Put(alice, "/api/settings/user", """{"values":{"ui.viewStrategy":"tabs","ui.theme":"secret-theme"}}""")).Json();
        var seenByBob = await Get(bob);
        Assert.Equal(JsonValueKind.Null, Entry(seenByBob, "ui.theme").GetProperty("user").ValueKind);
        Assert.Equal("single", Entry(seenByBob, "ui.viewStrategy").GetProperty("value").GetString());
        Assert.Equal(0, seenByBob.GetProperty("userVersion").GetInt32());
        // Bob's writes and resets never touch Alice's row.
        await (await Put(bob, "/api/settings/user", """{"values":{"ui.viewStrategy":"single"}}""")).Json();
        await (await bob.DeleteAsync("/api/settings/user")).Json();
        Assert.Equal("secret-theme", Entry(await Get(alice), "ui.theme").GetProperty("value").GetString());
    }

    [Fact]
    public async Task OrganizationDefaults_StayInTheirTenant()
    {
        var a = new Tenant(stack);
        var b = new Tenant(stack);
        await (await Put(a.As(Guid.CreateVersion7(), SampleRoles.Administrator), "/api/settings/tenant",
            """{"values":{"ui.viewStrategy":"tabs"},"locked":["ui.viewStrategy"]}""")).Json();
        var seenByB = await Get(b.Manager);
        Assert.Equal(0, seenByB.GetProperty("tenantVersion").GetInt32());
        Assert.False(Entry(seenByB, "ui.viewStrategy").GetProperty("locked").GetBoolean());
        Assert.Equal(JsonValueKind.Null, Entry(seenByB, "ui.viewStrategy").GetProperty("tenant").ValueKind);
        Assert.True(Entry(await Get(a.Manager), "ui.viewStrategy").GetProperty("locked").GetBoolean());
        // Same user id in another tenant: still nothing of A's.
        var shared = Guid.CreateVersion7();
        await (await Put(a.As(shared, SampleRoles.Manager), "/api/settings/user", """{"values":{"ui.maxTabs":3}}""")).Json();
        Assert.Equal(JsonValueKind.Null, Entry(await Get(b.As(shared, SampleRoles.Manager)), "ui.maxTabs").GetProperty("user").ValueKind);
        var audits = await stack.AdminScalarAsync(
            $"SELECT count(*) FROM keel.audit_log WHERE tenant_id = '{a.Id}' AND entity_id = 'Keel.Settings' AND object_id = '{a.Id}'");
        Assert.Equal("1", audits);
        Assert.Equal("0", await stack.AdminScalarAsync($"SELECT count(*) FROM keel.audit_log WHERE tenant_id = '{b.Id}'"));
    }

    [Fact]
    public async Task TenantWrites_NeedTheCapability_DenyWinsOverAdministrative()
    {
        var t = new Tenant(stack);
        foreach (var client in new[]
                 {
                     t.Manager, t.As(Guid.CreateVersion7(), SampleRoles.Viewer),
                     t.As(Guid.CreateVersion7(), SampleRoles.Administrator, TestRoles.NoSettings),
                 })
        {
            foreach (var response in new[] { await Put(client, "/api/settings/tenant", """{"values":{"ui.viewStrategy":"tabs"}}"""), await client.DeleteAsync("/api/settings/tenant") })
            {
                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
                Assert.Contains("keel.forbidden.settings", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
            }
        }
        // AllowSettings grants it without an administrative role.
        await (await Put(t.As(Guid.CreateVersion7(), TestRoles.SettingsEditor), "/api/settings/tenant", """{"values":{"ui.maxTabs":5}}""")).Json();
        Assert.Equal(5, Entry(await Get(t.Manager), "ui.maxTabs").GetProperty("value").GetInt32());
        Assert.Equal(HttpStatusCode.Unauthorized, (await stack.Anonymous().GetAsync("/api/settings")).StatusCode);
    }

    [Fact]
    public async Task UnknownKeys_AndOrganizationOnlyShapes_AreRejected()
    {
        var t = new Tenant(stack);
        var admin = t.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        foreach (var (client, url, json) in new[]
                 {
                     (t.Manager, "/api/settings/user", """{"values":{"keel.tenantId":"x"}}"""),
                     (t.Manager, "/api/settings/user", """{"values":{},"locked":["ui.viewStrategy"]}"""),
                     (t.Manager, "/api/settings/user", """{"values":{"ui.theme":"../../etc"}}"""),
                     (admin, "/api/settings/tenant", """{"values":{"ui.unknown":1}}"""),
                     (admin, "/api/settings/tenant", """{"locked":["ui.unknown"]}"""),
                 })
            Assert.Equal(HttpStatusCode.BadRequest, (await Put(client, url, json)).StatusCode);
        Assert.Equal((0, 0), ((await Get(admin)).GetProperty("tenantVersion").GetInt32(), (await Get(t.Manager)).GetProperty("userVersion").GetInt32()));
    }

    [Fact]
    public async Task ViewAs_IsReadOnly_AndHidesTheViewedUsersPreferences()
    {
        var t = new Tenant(stack);
        var viewed = Guid.CreateVersion7();
        await (await Put(t.As(viewed, SampleRoles.Sales), "/api/settings/user", """{"values":{"ui.theme":"private-choice"}}""")).Json();
        var admin = t.As(Guid.CreateVersion7(), SampleRoles.Administrator);
        var json = await (await admin.PostJson("/api/security/view-as", $$"""{"roles":["Sales"],"userId":"{{viewed}}","reason":"settings check"}""")).Json();
        var view = stack.Factory.CreateClient();
        view.DefaultRequestHeaders.Authorization = admin.DefaultRequestHeaders.Authorization;
        view.DefaultRequestHeaders.Add("X-Keel-View-As", json.GetProperty("token").GetString());
        var seen = await Get(view);
        Assert.Equal((false, false), (seen.GetProperty("canEditTenant").GetBoolean(), seen.GetProperty("canEditUser").GetBoolean()));
        Assert.Equal(JsonValueKind.Null, seen.GetProperty("userVersion").ValueKind);
        Assert.Equal(JsonValueKind.Null, Entry(seen, "ui.theme").GetProperty("user").ValueKind);
        foreach (var response in new[]
                 {
                     await Put(view, "/api/settings/user", """{"values":{"ui.theme":"hijack"}}"""),
                     await view.DeleteAsync("/api/settings/user"),
                     await Put(view, "/api/settings/tenant", """{"values":{"ui.viewStrategy":"tabs"}}"""),
                     await view.DeleteAsync("/api/settings/tenant"),
                 })
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Contains("keel.viewAs.readOnly", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
        Assert.Equal(0, (await Get(admin)).GetProperty("tenantVersion").GetInt32());
    }

    [Fact]
    public async Task Rls_HidesOtherUsersAndTenantsRows_ForTheAppRole()
    {
        var a = new Tenant(stack);
        var b = new Tenant(stack);
        var owner = Guid.CreateVersion7();
        await (await Put(a.As(owner, SampleRoles.Manager), "/api/settings/user", """{"values":{"ui.theme":"rls-probe"}}""")).Json();
        await (await Put(a.As(Guid.CreateVersion7(), SampleRoles.Administrator), "/api/settings/tenant", """{"values":{"ui.theme":"rls-org"}}""")).Json();
        await using var connection = new NpgsqlConnection(stack.AppConnectionString);
        await connection.OpenAsync();
        async Task<long> CountAsync(string table, Guid? tenant, Guid? user)
        {
            await using var command = new NpgsqlCommand(
                $"SELECT set_config('app.tenant_id', @t, false), set_config('app.user_id', @u, false); SELECT count(*) FROM keel.{table}", connection);
            command.Parameters.AddWithValue("t", tenant?.ToString() ?? "");
            command.Parameters.AddWithValue("u", user?.ToString() ?? "");
            await using var reader = await command.ExecuteReaderAsync();
            await reader.NextResultAsync();
            await reader.ReadAsync();
            return reader.GetInt64(0);
        }
        Assert.Equal(1, await CountAsync("user_settings", a.Id, owner));
        Assert.Equal(0, await CountAsync("user_settings", a.Id, Guid.CreateVersion7())); // another user of the same tenant
        Assert.Equal(0, await CountAsync("user_settings", b.Id, owner));
        Assert.Equal(0, await CountAsync("user_settings", null, null));
        Assert.Equal(1, await CountAsync("tenant_settings", a.Id, Guid.CreateVersion7()));
        Assert.Equal(0, await CountAsync("tenant_settings", b.Id, null));
        await using var insert = new NpgsqlCommand(
            $"SELECT set_config('app.tenant_id', '{a.Id}', false), set_config('app.user_id', '{Guid.CreateVersion7()}', false); " +
            $"INSERT INTO keel.user_settings (tenant_id, user_id) VALUES ('{a.Id}', '{Guid.CreateVersion7()}')", connection);
        var ex = await Assert.ThrowsAsync<PostgresException>(() => insert.ExecuteNonQueryAsync());
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, ex.SqlState); // owner policy WITH CHECK
    }
}
