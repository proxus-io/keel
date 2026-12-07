using Npgsql;

namespace Keel.Integration.Tests;

/// <summary>(9) PostgreSQL row-level security as defense-in-depth: direct SQL as the application role keel_app, without the
/// compiler's tenant predicate, still only sees and writes the tenant set by <c>set_config('app.tenant_id', .., true)</c>.</summary>
public sealed class RlsTests(KeelStack stack)
{
    private async Task<NpgsqlConnection> OpenAppAsync()
    {
        var connection = new NpgsqlConnection(stack.AppConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    private static async Task SetTenantAsync(NpgsqlConnection connection, NpgsqlTransaction tx, Guid tenant)
    {
        await using var set = new NpgsqlCommand("SELECT set_config('app.tenant_id', $1, true)", connection, tx);
        set.Parameters.Add(new NpgsqlParameter { Value = tenant.ToString() });
        await set.ExecuteScalarAsync();
    }

    private static async Task<long> ScalarAsync(NpgsqlConnection connection, NpgsqlTransaction? tx, string sql, params object[] args)
    {
        await using var command = new NpgsqlCommand(sql, connection, tx);
        foreach (var arg in args) command.Parameters.Add(new NpgsqlParameter { Value = arg });
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    [Theory]
    [InlineData("inventory.product")]
    [InlineData("inventory.category")]
    [InlineData("inventory.customer")]
    [InlineData("inventory.stock_movement")]
    [InlineData("telemetry.device")]
    public async Task WithoutTenantSetting_AppRoleSeesNoRows(string table)
    {
        await using var connection = await OpenAppAsync();
        Assert.Equal(0, await ScalarAsync(connection, null, $"SELECT count(*) FROM {table}"));
        Assert.Equal(0, await ScalarAsync(connection, null, $"SELECT count(*) FROM {table} WHERE tenant_id = $1", DemoTenants.TenantA));
    }

    [Fact]
    public async Task WithTenantA_OnlyTenantARowsAreVisible()
    {
        await using var connection = await OpenAppAsync();
        await using (var tx = await connection.BeginTransactionAsync())
        {
            await SetTenantAsync(connection, tx, DemoTenants.TenantA);
            Assert.Equal(40, await ScalarAsync(connection, tx, "SELECT count(*) FROM inventory.product"));
            Assert.Equal(0, await ScalarAsync(connection, tx, "SELECT count(*) FROM inventory.product WHERE tenant_id <> $1", DemoTenants.TenantA));
            Assert.Equal(0, await ScalarAsync(connection, tx, "SELECT count(*) FROM inventory.product WHERE tenant_id = $1", DemoTenants.TenantB));
            // A join cannot reach the other tenant either.
            Assert.Equal(0, await ScalarAsync(connection, tx,
                "SELECT count(*) FROM inventory.product p JOIN inventory.category c ON c.id = p.category_id WHERE c.tenant_id <> p.tenant_id"));
            await tx.CommitAsync();
        }
        // set_config(.., true) is transaction-local: the pooled session is back to "no tenant".
        Assert.Equal(0, await ScalarAsync(connection, null, "SELECT count(*) FROM inventory.product"));
    }

    [Fact]
    public async Task Insert_WithMismatchedTenant_FailsWithCheck()
    {
        await using var connection = await OpenAppAsync();
        await using var tx = await connection.BeginTransactionAsync();
        await SetTenantAsync(connection, tx, DemoTenants.TenantA);
        await using var insert = new NpgsqlCommand("INSERT INTO inventory.category (tenant_id, id, name) VALUES ($1, $2, 'Smuggled')", connection, tx);
        insert.Parameters.Add(new NpgsqlParameter { Value = DemoTenants.TenantB });
        insert.Parameters.Add(new NpgsqlParameter { Value = Guid.CreateVersion7() });
        var error = await Assert.ThrowsAsync<PostgresException>(() => insert.ExecuteNonQueryAsync());
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
        Assert.Contains("row-level security", error.MessageText);
    }

    [Fact]
    public async Task Insert_WithoutTenantSetting_Fails()
    {
        await using var connection = await OpenAppAsync();
        await using var insert = new NpgsqlCommand("INSERT INTO inventory.category (tenant_id, id, name) VALUES ($1, $2, 'Orphan')", connection);
        insert.Parameters.Add(new NpgsqlParameter { Value = DemoTenants.TenantA });
        insert.Parameters.Add(new NpgsqlParameter { Value = Guid.CreateVersion7() });
        var error = await Assert.ThrowsAsync<PostgresException>(() => insert.ExecuteNonQueryAsync());
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
    }

    [Fact]
    public async Task Update_MovingARowToAnotherTenant_FailsWithCheck()
    {
        await using var connection = await OpenAppAsync();
        await using var tx = await connection.BeginTransactionAsync();
        await SetTenantAsync(connection, tx, DemoTenants.TenantA);
        await using var update = new NpgsqlCommand("UPDATE inventory.category SET tenant_id = $1", connection, tx);
        update.Parameters.Add(new NpgsqlParameter { Value = DemoTenants.TenantB });
        var error = await Assert.ThrowsAsync<PostgresException>(() => update.ExecuteNonQueryAsync());
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
    }

    [Fact]
    public async Task UpdateAndDelete_OfOtherTenantRows_AffectNothing()
    {
        await using var connection = await OpenAppAsync();
        await using var tx = await connection.BeginTransactionAsync();
        await SetTenantAsync(connection, tx, DemoTenants.TenantB);
        await using (var update = new NpgsqlCommand("UPDATE inventory.product SET stock = -1 WHERE tenant_id = $1", connection, tx))
        {
            update.Parameters.Add(new NpgsqlParameter { Value = DemoTenants.TenantA });
            Assert.Equal(0, await update.ExecuteNonQueryAsync());
        }
        await using (var delete = new NpgsqlCommand("DELETE FROM inventory.product WHERE tenant_id = $1", connection, tx))
        {
            delete.Parameters.Add(new NpgsqlParameter { Value = DemoTenants.TenantA });
            Assert.Equal(0, await delete.ExecuteNonQueryAsync());
        }
        await tx.RollbackAsync();
    }

    [Fact]
    public async Task AppRole_CannotSwitchRlsOff()
    {
        await using var connection = await OpenAppAsync();
        await using (var tx = await connection.BeginTransactionAsync())
        {
            await using var off = new NpgsqlCommand("SET LOCAL row_security = off; SELECT count(*) FROM inventory.product", connection, tx);
            var error = await Assert.ThrowsAsync<PostgresException>(() => off.ExecuteScalarAsync());
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
        }
        await using var disable = new NpgsqlCommand("ALTER TABLE inventory.product DISABLE ROW LEVEL SECURITY", connection);
        var notOwner = await Assert.ThrowsAsync<PostgresException>(() => disable.ExecuteNonQueryAsync());
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, notOwner.SqlState);
        Assert.Equal(0, await ScalarAsync(connection, null, "SELECT count(*) FROM pg_roles WHERE rolname = current_user AND (rolsuper OR rolbypassrls)"));
    }
}
