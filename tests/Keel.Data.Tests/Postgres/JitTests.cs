using Keel.Data.Postgres;
using Keel.Data.Postgres.Ddl;
using Npgsql;

namespace Keel.Data.Tests.Postgres;

/// <summary><c>keel bootstrap-roles</c> switches PostgreSQL JIT off for the app and dispatcher roles in the Keel database only.</summary>
public sealed class JitTests(PostgresFixture pg)
{
    [Fact]
    public async Task BootstrappedAppAndDispatcherRoles_RunWithJitOff_InTheKeelDatabase()
    {
        Assert.Equal("off", await ShowJitAsync(pg.AppConnectionString()));
        Assert.Equal("off", await ShowJitAsync(pg.DispatcherConnectionString()));
        Assert.Equal("on", await ShowJitAsync(pg.OwnerConnectionString())); // migrations keep the server default
    }

    [Fact]
    public void Script_SetsJitPerDatabase_AndResetsItWhenEnabled()
    {
        var off = PgBootstrap.Script("plant", null, null);
        Assert.Contains($"ALTER ROLE {PostgresDdl.AppRole} IN DATABASE \"plant\" SET jit = off;", off);
        Assert.Contains($"ALTER ROLE {PostgresDdl.DispatcherRole} IN DATABASE \"plant\" SET jit = off;", off);
        Assert.DoesNotContain($"ALTER ROLE {PostgresDdl.OwnerRole} IN DATABASE", off);

        var on = PgBootstrap.Script("plant", null, null, disableJit: false);
        Assert.Contains($"ALTER ROLE {PostgresDdl.AppRole} IN DATABASE \"plant\" RESET jit;", on);
        Assert.DoesNotContain("SET jit = off", on);
    }

    private static async Task<string> ShowJitAsync(string connectionString)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("SHOW jit", connection);
        return (string)(await command.ExecuteScalarAsync(ct))!;
    }
}
