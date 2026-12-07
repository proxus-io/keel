using System.Text;
using Keel.Data.ClickHouse;
using Keel.Data.Postgres.Ddl;
using Keel.Data.Postgres.Migrations;
using Keel.Metadata;
using Keel.Tooling.Emit;
using Npgsql;

namespace Keel.Tooling;

/// <summary>Configuration lookup (an <c>IConfiguration</c> fits through <see cref="KeelSettings"/>: <c>new(key => config[key])</c>).</summary>
public interface IKeelSettings
{
    string? this[string key] { get; }
}

public sealed class KeelSettings(Func<string, string?> lookup) : IKeelSettings
{
    public KeelSettings(IReadOnlyDictionary<string, string?> values) : this(key => values.TryGetValue(key, out var v) ? v : null) { }

    public string? this[string key] => lookup(key);

    /// <summary>Setting keys understood by <see cref="KeelCommands"/>.</summary>
    public static class Keys
    {
        public const string DatabaseDirectory = "Keel:Database:Directory";
        public const string OwnerConnectionString = "ConnectionStrings:KeelOwner";
        public const string AdminConnectionString = "ConnectionStrings:KeelAdmin";
        public const string OwnerPassword = "Keel:Postgres:OwnerPassword";
        public const string AppPassword = "Keel:Postgres:AppPassword";
        /// <summary>Password of the outbox dispatcher role <c>keel_dispatcher</c> (<c>keel bootstrap-roles</c>; absent: the role is created
        /// without a password and cannot log in).</summary>
        public const string DispatcherPassword = "Keel:Postgres:DispatcherPassword";
        /// <summary><c>off</c> (default) or <c>on</c>: PostgreSQL JIT for the app and dispatcher roles in this database
        /// (<c>keel bootstrap-roles</c>; <c>on</c> resets the roles to the server's <c>jit</c> setting).</summary>
        public const string PostgresJit = "Keel:Postgres:Jit";
        public const string AppConnectionString = "ConnectionStrings:KeelApp";
        public const string DispatcherConnectionString = "ConnectionStrings:KeelDispatcher";
        /// <summary><c>true</c>: <c>keel ch apply</c> also creates the audit copy table <c>keel_audit</c>.</summary>
        public const string AuditClickHouse = "Keel:Audit:ClickHouse";
        /// <summary><c>all</c>: every entity is audited (history paths in <c>keel emit openapi</c>).</summary>
        public const string AuditMode = "Keel:Audit:Mode";
        public const string ClickHouseEndpoint = "Keel:ClickHouse:Endpoint";
        public const string ClickHouseUser = "Keel:ClickHouse:User";
        public const string ClickHousePassword = "Keel:ClickHouse:Password";
        /// <summary>DDL/access-management user of <c>keel ch apply</c>. When set and different from <see cref="ClickHouseUser"/>,
        /// the command also creates <see cref="ClickHouseUser"/> as the host's restricted user with tenant row policies.</summary>
        public const string ClickHouseAdminUser = "Keel:ClickHouse:AdminUser";
        public const string ClickHouseAdminPassword = "Keel:ClickHouse:AdminPassword";
        public const string OpenApiTitle = "Keel:OpenApi:Title";
        public const string OpenApiVersion = "Keel:OpenApi:Version";
    }
}

/// <summary>
/// The <c>keel</c> command set, hosted by any application (<c>if (await KeelCommands.TryRunAsync(args, registry, settings)) return;</c>):
/// <list type="bullet">
/// <item><c>keel emit ts &lt;dir&gt;</c> — keel.g.ts + keel.model.g.json</item>
/// <item><c>keel emit openapi &lt;file&gt;</c> — OpenAPI 3.1 JSON</item>
/// <item><c>keel emit ddl &lt;dir&gt;</c> — postgres.sql + clickhouse.sql</item>
/// <item><c>keel emit jsonld-context|shacl|skos|ttl &lt;file&gt;</c> — linked-data schema exports (see <c>KeelCommands.Semantic.cs</c>)</item>
/// <item><c>keel migrate diff &lt;name&gt; [--allow-destructive] [--init]</c> — db/migrations/{ts}_{name}.sql + db/snapshot.json</item>
/// <item><c>keel migrate apply</c> — applies pending migrations as the owner role (ConnectionStrings:KeelOwner)</item>
/// <item>The database directory is <c>Keel:Database:Directory</c> (default <c>db</c>, relative to the working directory). Both migrate
/// commands print its absolute path and fail when it holds no migration history — <c>--init</c> starts a new one — so running them
/// from the wrong directory cannot silently report "up to date" or create a second history.</item>
/// <item><c>keel migrate status</c> — compares the model with <c>snapshot.json</c> (files only) and lists pending statements</item>
/// <item><c>keel migrate pending</c> — compares the migration files with the database's history (exit 3 pending, 4 database ahead);
/// <c>keel version</c> — the build's informational version (see <c>KeelCommands.Deploy.cs</c>)</item>
/// <item><c>keel db ensure</c> — creates the database of ConnectionStrings:KeelOwner when missing (as ConnectionStrings:KeelAdmin)</item>
/// <item><c>keel dev [flags]</c> — the developer loop (<c>Keel:Dev</c>, see <see cref="Dev.DevOptions"/>); <c>keel doctor</c> — its read-only
/// prerequisite checks (exit 1 on a problem)</item>
/// <item><c>keel ch apply</c> — creates ClickHouse databases/tables as <c>Keel:ClickHouse:AdminUser</c> (default: <c>User</c>) and,
/// when the admin user differs from <c>Keel:ClickHouse:User</c>, that user as the host's restricted user (SELECT/INSERT on telemetry
/// tables only, tenant row policies, see <see cref="ClickHouseTenantPolicy"/>)</item>
/// <item><c>keel bootstrap-roles</c> — creates keel_owner/keel_app/keel_dispatcher as a superuser (ConnectionStrings:KeelAdmin)</item>
/// <item><c>keel audit verify --tenant &lt;id&gt; [--from-block n] | --all-tenants</c> — verifies audit hash chains (exit 2 when broken)</item>
/// <item><c>keel audit partitions [--ahead n]</c> — creates monthly audit_log partitions, moving rows already in the default partition (owner role)</item>
/// <item><c>keel outbox list [--dead] | retry &lt;id&gt; | retry --consumer &lt;name&gt; | purge --consumer &lt;name&gt;</c> — outbox
/// operations (ConnectionStrings:KeelDispatcher)</item>
/// </list>
/// <see cref="TryRunAsync"/> returns true when <paramref name="args"/> is a keel command (handled, successfully or not);
/// failures print the reason and set <see cref="Environment.ExitCode"/> to 1. <see cref="RunAsync"/> returns the exit code.
/// </summary>
public static partial class KeelCommands
{
    public const string Usage = """
        Usage:
          keel emit ts <dir>
          keel emit openapi <file>
          keel emit ddl <dir>
          keel emit jsonld-context|shacl|skos|ttl <file>
          keel migrate diff <name> [--allow-destructive] [--init]
          keel migrate apply
          keel migrate status
          keel migrate pending
          keel db ensure
          keel ch apply
          keel bootstrap-roles
          keel audit verify --tenant <id> [--from-block <n>] | --all-tenants
          keel audit partitions [--ahead <months>]
          keel outbox list [--dead]
          keel outbox retry <id> | --consumer <name>
          keel outbox purge --consumer <name>
          keel dev [--no-ui] [--no-watch] [--no-docker] [--seed] [--auto-migrate <name>] [--dry-run]
          keel doctor [--no-ui] [--no-docker]
          keel version
        """;

    public static async Task<bool> TryRunAsync(string[] args, ModelRegistry registry, IKeelSettings settings,
        TextWriter? output = null, CancellationToken cancellationToken = default)
    {
        var code = await RunAsync(args, registry, settings, output, cancellationToken);
        if (code < 0) return false;
        if (code > 0) Environment.ExitCode = code;
        return true;
    }

    /// <summary>Runs a keel command. Returns -1 when <paramref name="args"/> is not a keel command, 0 on success, 1 on failure
    /// (2: <c>audit verify</c> found a broken chain).</summary>
    public static async Task<int> RunAsync(string[] args, ModelRegistry registry, IKeelSettings settings,
        TextWriter? output = null, CancellationToken cancellationToken = default)
    {
        if (args.Length == 0 || args[0] != "keel") return -1;
        output ??= Console.Out;
        try
        {
            return await RunCoreAsync(args[1..], registry, settings, output, cancellationToken);
        }
        catch (Exception ex) when (ex is MigrationException or CommandException or NpgsqlException or ClickHouseException
                                       or HttpRequestException or IOException or UnauthorizedAccessException or UriFormatException
                                       or Dev.DevConfigException)
        {
            await output.WriteLineAsync("keel: " + ex.Message);
            return 1;
        }
    }

    private static async Task<int> RunCoreAsync(string[] a, ModelRegistry registry, IKeelSettings settings, TextWriter output, CancellationToken ct)
    {
        var databaseDirectory = Path.GetFullPath(settings[KeelSettings.Keys.DatabaseDirectory] is { Length: > 0 } dbDir ? dbDir : "db");
        switch (a)
        {
            case ["emit", "ts", var dir]:
                Write(Path.Combine(dir, "keel.g.ts"), TypeScriptEmitter.Emit(registry), output);
                Write(Path.Combine(dir, "keel.model.g.json"), ModelJsonEmitter.Emit(registry), output);
                break;
            case ["emit", "openapi", var file]:
                Write(file, OpenApiEmitter.Emit(registry, settings[KeelSettings.Keys.OpenApiTitle] ?? "Keel API",
                    settings[KeelSettings.Keys.OpenApiVersion] ?? "1.0.0",
                    string.Equals(settings[KeelSettings.Keys.AuditMode], "all", StringComparison.OrdinalIgnoreCase)
                        ? new Runtime.Audit.AuditPolicy(Runtime.Audit.AuditScope.All) : null), output);
                break;
            case ["emit", "jsonld-context" or "shacl" or "skos" or "ttl", var file]:
                EmitSemantic(a[1], file, registry, settings, output);
                break;
            case ["emit", "ddl", var dir]:
                Write(Path.Combine(dir, "postgres.sql"), PostgresDdl.Generate(registry), output);
                Write(Path.Combine(dir, "clickhouse.sql"), ClickHouseDdl.Generate(registry), output);
                break;
            case ["migrate", "diff", var name, .. var flags]:
            {
                var allow = flags.Contains("--allow-destructive");
                var init = flags.Contains("--init");
                if (flags.Any(f => f is not ("--allow-destructive" or "--init")) || flags.Length != flags.Distinct().Count())
                    throw new CommandException("Unknown option: " + string.Join(' ', flags));
                await output.WriteLineAsync("Database directory: " + databaseDirectory);
                var hasSnapshot = File.Exists(Path.Combine(databaseDirectory, MigrationFiles.SnapshotFile));
                if (!hasSnapshot && !init)
                    throw new CommandException(NoHistory(databaseDirectory) + " Pass --init to start a new migration history there.");
                if (hasSnapshot && init)
                    throw new CommandException($"--init: '{databaseDirectory}' already has a migration history.");
                var path = MigrationFiles.CreateMigration(databaseDirectory, name, PgSchemaBuilder.Build(registry), allow, DateTimeOffset.UtcNow);
                await output.WriteLineAsync(path is null ? "No changes." : "Created " + path);
                break;
            }
            case ["migrate", "apply"]:
            {
                await output.WriteLineAsync("Database directory: " + databaseDirectory);
                if (!Directory.Exists(Path.Combine(databaseDirectory, MigrationFiles.MigrationsFolder)))
                    throw new CommandException(NoHistory(databaseDirectory));
                await using var dataSource = new NpgsqlSlimDataSourceBuilder(Required(settings, KeelSettings.Keys.OwnerConnectionString))
                    .EnableTransportSecurity().Build();
                await new MigrationRunner(dataSource).ApplyAsync(databaseDirectory, output, ct);
                break;
            }
            case ["ch", "apply"]:
            {
                using var http = new HttpClient();
                var hostUser = settings[KeelSettings.Keys.ClickHouseUser] is { Length: > 0 } hu ? hu : "default";
                var hostPassword = settings[KeelSettings.Keys.ClickHousePassword];
                var adminUser = settings[KeelSettings.Keys.ClickHouseAdminUser] is { Length: > 0 } au ? au : null;
                var client = new ClickHouseClient(http, new ClickHouseOptions
                {
                    Endpoint = new Uri(Required(settings, KeelSettings.Keys.ClickHouseEndpoint)),
                    User = adminUser ?? hostUser,
                    Password = adminUser is null ? hostPassword : settings[KeelSettings.Keys.ClickHouseAdminPassword],
                });
                foreach (var statement in ClickHouseDdl.Statements(registry)) await client.ExecuteAsync(statement, cancellationToken: ct);
                await output.WriteLineAsync("ClickHouse schema is up to date.");
                if (adminUser is not null && adminUser != hostUser)
                {
                    if (string.IsNullOrEmpty(hostPassword))
                        throw new CommandException($"'{KeelSettings.Keys.ClickHousePassword}' is required for the restricted user '{hostUser}'.");
                    foreach (var statement in ClickHouseTenantPolicy.Statements(registry, hostUser, hostPassword))
                        await client.ExecuteAsync(statement, cancellationToken: ct);
                    await output.WriteLineAsync($"ClickHouse user '{hostUser}' is restricted to telemetry tables and its request tenant (row policies).");
                }
                if (bool.TryParse(settings[KeelSettings.Keys.AuditClickHouse], out var auditCopy) && auditCopy)
                {
                    var restricted = adminUser is not null && adminUser != hostUser ? hostUser : null;
                    foreach (var statement in ClickHouseAuditSink.Statements(restricted)) await client.ExecuteAsync(statement, cancellationToken: ct);
                    await output.WriteLineAsync("ClickHouse audit table keel_audit is up to date.");
                }
                break;
            }
            case ["bootstrap-roles"]:
            {
                var builder = new NpgsqlConnectionStringBuilder(Required(settings, KeelSettings.Keys.AdminConnectionString));
                var database = builder.Database ?? throw new CommandException("The admin connection string has no Database.");
                await using var dataSource = new NpgsqlSlimDataSourceBuilder(builder.ConnectionString).EnableTransportSecurity().Build();
                await using var connection = await dataSource.OpenConnectionAsync(ct);
                await MigrationRunner.Execute(connection, null,
                    PgBootstrap.Script(database, settings[KeelSettings.Keys.OwnerPassword], settings[KeelSettings.Keys.AppPassword],
                        settings[KeelSettings.Keys.DispatcherPassword], disableJit: !JitEnabled(settings)), ct);
                await output.WriteLineAsync($"Roles {PostgresDdl.OwnerRole}, {PostgresDdl.AppRole} and {PostgresDdl.DispatcherRole} are ready" +
                    $" (JIT {(JitEnabled(settings) ? "server default" : "off")} for {PostgresDdl.AppRole} and {PostgresDdl.DispatcherRole} in {database}).");
                break;
            }
            case ["migrate", "status"]:
                await MigrateStatusAsync(registry, databaseDirectory, output);
                break;
            case ["migrate", "pending"]:
                return await MigratePendingAsync(settings, databaseDirectory, output, ct);
            case ["version"] or ["--version"]:
                await VersionAsync(output);
                break;
            case ["db", "ensure"]:
                await EnsureDatabaseAsync(settings, output, ct);
                break;
            case ["dev", .. var rest]:
                return await DevAsync(rest, registry, settings, output, ct);
            case ["doctor", .. var rest]:
                return await DoctorAsync(rest, registry, settings, output, ct);
            case ["audit", .. var rest]:
                return await AuditAsync(rest, settings, output, ct);
            case ["outbox", .. var rest]:
                return await OutboxAsync(rest, settings, output, ct);
            default:
                await output.WriteLineAsync(Usage);
                return a is [] or ["help"] ? 0 : 1;
        }
        return 0;
    }

    private static string NoHistory(string directory) =>
        $"No migration history at '{directory}' (no {MigrationFiles.SnapshotFile} / {MigrationFiles.MigrationsFolder}/). Run the command " +
        $"from the host project directory or set '{KeelSettings.Keys.DatabaseDirectory}'.";

    private static string Required(IKeelSettings settings, string key) =>
        settings[key] is { Length: > 0 } v ? v : throw new CommandException($"Missing setting '{key}'.");

    /// <summary><see cref="KeelSettings.Keys.PostgresJit"/>: <c>on</c> keeps the server's JIT, <c>off</c> or absent disables it.</summary>
    private static bool JitEnabled(IKeelSettings settings) => settings[KeelSettings.Keys.PostgresJit] switch
    {
        null or "" or "off" or "false" => false,
        "on" or "true" => true,
        var v => throw new CommandException($"'{KeelSettings.Keys.PostgresJit}' must be 'on' or 'off', not '{v}'."),
    };

    private static void Write(string path, string content, TextWriter output)
    {
        if (Path.GetDirectoryName(Path.GetFullPath(path)) is { } dir) Directory.CreateDirectory(dir);
        File.WriteAllText(path, content, new UTF8Encoding(false));
        output.WriteLine("Wrote " + path);
    }

    private sealed class CommandException(string message) : Exception(message);
}
