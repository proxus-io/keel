using Npgsql;

namespace Keel.Data.Tests.Postgres;

/// <summary>
/// <c>keel.dashboard</c> / <c>keel.dashboard_version</c> row-level security with raw SQL as the application role (no server code involved):
/// another user's personal dashboard and its history are invisible and unchangeable, role-scoped ones are visible to the roles named by
/// the transaction-local <c>app.roles</c>, organization-settings editors (<c>app.dashboard_admin</c>) see every shared one, never personal ones.
/// </summary>
public sealed class DashboardRlsTests(PostgresFixture pg)
{
    private readonly Guid _tenant = Guid.CreateVersion7(), _alice = Guid.CreateVersion7(), _bob = Guid.CreateVersion7();

    private async Task<long> RunAsync(Guid user, string roles, bool admin, string sql, Guid? tenant = null)
    {
        await using var connection = new NpgsqlConnection(pg.AppConnectionString());
        await connection.OpenAsync();
        await using var tx = await connection.BeginTransactionAsync();
        await using (var context = new NpgsqlCommand(
            "SELECT set_config('app.tenant_id', $1, true), set_config('app.user_id', $2, true), set_config('app.roles', $3, true), set_config('app.dashboard_admin', $4, true)",
            connection, tx))
        {
            context.Parameters.Add(new NpgsqlParameter { Value = (tenant ?? _tenant).ToString() });
            context.Parameters.Add(new NpgsqlParameter { Value = user.ToString() });
            context.Parameters.Add(new NpgsqlParameter { Value = roles });
            context.Parameters.Add(new NpgsqlParameter { Value = admin ? "on" : "" });
            await context.ExecuteNonQueryAsync();
        }
        await using var command = new NpgsqlCommand(sql, connection, tx);
        var result = await command.ExecuteScalarAsync();
        await tx.CommitAsync();
        return result is null or DBNull ? 0 : Convert.ToInt64(result, System.Globalization.CultureInfo.InvariantCulture);
    }

    private async Task<Guid> CreateAsync(Guid owner, short scope, string viewRoles, string editRoles = "")
    {
        var id = Guid.CreateVersion7();
        await RunAsync(owner, "", false, $$"""
            WITH d AS (INSERT INTO keel.dashboard (tenant_id, id, owner_id, owner_name, scope, view_roles, edit_roles, title, doc, updated_by, updated_by_name)
                VALUES ('{{_tenant}}', '{{id}}', '{{owner}}', 'o', {{scope}}, '{{{viewRoles}}}', '{{{editRoles}}}', 't', '{}', '{{owner}}', 'o') RETURNING id)
            INSERT INTO keel.dashboard_version (tenant_id, dashboard_id, version, owner_id, doc, created_by, created_by_name)
            SELECT '{{_tenant}}', id, 1, '{{owner}}', '{}', '{{owner}}', 'o' FROM d RETURNING 1
            """);
        return id;
    }

    [Fact]
    public async Task PersonalDashboards_AreTheOwners_SharedOnesFollowRolesAndTenant()
    {
        var personal = await CreateAsync(_alice, 1, "");
        var roles = await CreateAsync(_alice, 2, "Ops", "Planners");
        var tenant = await CreateAsync(_alice, 3, "");
        const string count = "SELECT count(*) FROM keel.dashboard";
        const string versions = "SELECT count(*) FROM keel.dashboard_version";

        Assert.Equal(3, await RunAsync(_alice, "", false, count));
        Assert.Equal(3, await RunAsync(_alice, "", false, versions));
        // Bob without roles: the tenant-wide one only (no tenant predicate needed: RLS decides).
        Assert.Equal(1, await RunAsync(_bob, "", false, count));
        Assert.Equal(1, await RunAsync(_bob, "", false, versions));
        Assert.Equal(0, await RunAsync(_bob, "", false, $"SELECT count(*) FROM keel.dashboard WHERE id = '{personal}'"));
        Assert.Equal(0, await RunAsync(_bob, "", false, $"SELECT count(*) FROM keel.dashboard_version WHERE dashboard_id = '{personal}'"));
        // View roles and edit roles both open a role-scoped dashboard.
        Assert.Equal(2, await RunAsync(_bob, "Ops", false, count));
        Assert.Equal(2, await RunAsync(_bob, "Viewer,Planners", false, count));
        Assert.Equal(1, await RunAsync(_bob, "Op", false, count));
        // Organization-settings editors: every shared dashboard, never a personal one.
        Assert.Equal(2, await RunAsync(_bob, "", true, count));
        Assert.Equal(0, await RunAsync(_bob, "", true, $"SELECT count(*) FROM keel.dashboard WHERE id = '{personal}'"));
        // Another tenant sees nothing.
        Assert.Equal(0, await RunAsync(_alice, "Ops", true, count, Guid.CreateVersion7()));

        // Writes: invisible rows cannot be changed or deleted; a row cannot be inserted for someone else.
        Assert.Equal(0, await RunAsync(_bob, "", true, $"WITH u AS (UPDATE keel.dashboard SET title = 'x' WHERE id = '{personal}' RETURNING 1) SELECT count(*) FROM u"));
        Assert.Equal(0, await RunAsync(_bob, "", false, $"WITH u AS (DELETE FROM keel.dashboard WHERE id = '{roles}' RETURNING 1) SELECT count(*) FROM u"));
        await Assert.ThrowsAsync<PostgresException>(() => RunAsync(_bob, "", false, $$"""
            INSERT INTO keel.dashboard (tenant_id, owner_id, owner_name, scope, title, doc, updated_by, updated_by_name)
            VALUES ('{{_tenant}}', '{{_alice}}', 'o', 1, 't', '{}', '{{_bob}}', 'b') RETURNING 1
            """));
        Assert.Equal(1, await RunAsync(_bob, "Planners", false, $"WITH u AS (UPDATE keel.dashboard SET title = 'edited' WHERE id = '{roles}' RETURNING 1) SELECT count(*) FROM u"));
    }
}
