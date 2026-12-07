using Keel.Data.Postgres;
using Keel.Data.Postgres.Ddl;
using Keel.Tooling;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Keel.Data.Tests;

/// <summary>
/// postgres:18 with the production setup: roles bootstrapped by a superuser (<c>keel bootstrap-roles</c>), schema migrated by
/// <c>keel_owner</c> (<c>keel migrate diff</c> + <c>keel migrate apply</c>), application access as <c>keel_app</c> (RLS enforced).
/// </summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    public const string Database = "keel";
    public const string OwnerPassword = "owner-pw";
    public const string AppPassword = "app'pw\"x"; // exercises literal escaping in the bootstrap script
    public const string DispatcherPassword = "dispatcher-pw";

    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:18")
        .WithDatabase(Database).WithUsername("postgres").WithPassword("postgres").Build();

    public string AdminConnectionString { get; private set; } = "";
    public string DatabaseDirectory { get; private set; } = "";
    public KeelPostgresDataSource App { get; private set; } = null!;
    public PostgresExecutor Executor { get; private set; } = null!;

    public string ConnectionString(string user, string password, string database = Database) =>
        new NpgsqlConnectionStringBuilder(AdminConnectionString) { Username = user, Password = password, Database = database }.ConnectionString;

    public string OwnerConnectionString(string database = Database) => ConnectionString(PostgresDdl.OwnerRole, OwnerPassword, database);
    public string AppConnectionString(string database = Database) => ConnectionString(PostgresDdl.AppRole, AppPassword, database);
    public string DispatcherConnectionString(string database = Database) => ConnectionString(PostgresDdl.DispatcherRole, DispatcherPassword, database);

    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        AdminConnectionString = _container.GetConnectionString();
        DatabaseDirectory = Scratch("pg-db");
        var output = new StringWriter();
        var settings = new KeelSettings(new Dictionary<string, string?>
        {
            [KeelSettings.Keys.AdminConnectionString] = AdminConnectionString,
            [KeelSettings.Keys.OwnerConnectionString] = OwnerConnectionString(),
            [KeelSettings.Keys.OwnerPassword] = OwnerPassword,
            [KeelSettings.Keys.AppPassword] = AppPassword,
            [KeelSettings.Keys.DispatcherPassword] = DispatcherPassword,
            [KeelSettings.Keys.DatabaseDirectory] = DatabaseDirectory,
        });
        foreach (var command in new[] { "keel bootstrap-roles", "keel migrate diff init --init", "keel migrate apply" })
        {
            Assert.True(await KeelCommands.RunAsync(command.Split(' '), Registry, settings, output) == 0, output.ToString());
        }
        App = new KeelPostgresDataSource(AppConnectionString());
        Executor = new PostgresExecutor(App, Pg);
    }

    /// <summary>A new, empty database prepared like the main one (roles exist cluster-wide).</summary>
    public async Task<string> CreateDatabaseAsync(string prefix)
    {
        var name = prefix + "_" + Guid.NewGuid().ToString("N")[..10];
        await using var connection = new NpgsqlConnection(AdminConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            $"CREATE DATABASE {name}; GRANT CONNECT, CREATE, TEMPORARY ON DATABASE {name} TO {PostgresDdl.OwnerRole}; " +
            $"GRANT CONNECT ON DATABASE {name} TO {PostgresDdl.AppRole};", connection);
        await command.ExecuteNonQueryAsync();
        return name;
    }

    /// <summary>Runs SQL as the superuser against <paramref name="database"/> and returns the first column of every row.</summary>
    public async Task<List<string>> AdminQueryAsync(string sql, string database = Database)
    {
        await using var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(AdminConnectionString) { Database = database }.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var result = new List<string>();
        while (await reader.ReadAsync()) result.Add(reader.IsDBNull(0) ? "NULL" : Convert.ToString(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture)!);
        return result;
    }

    public async ValueTask DisposeAsync()
    {
        if (App is not null) await App.DisposeAsync();
        await _container.DisposeAsync();
    }
}
