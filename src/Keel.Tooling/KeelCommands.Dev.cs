using System.Runtime.InteropServices;
using Keel.Data.Postgres.Ddl;
using Keel.Data.Postgres.Migrations;
using Keel.Metadata;
using Keel.Tooling.Dev;
using Npgsql;

namespace Keel.Tooling;

/// <summary>
/// The developer loop: <c>keel dev</c> (checks, compose services, database, migrations, ClickHouse, seed, TypeScript clients, then the host
/// under <c>dotnet watch</c> and the Vite dev server), <c>keel doctor</c> (the read-only checks), <c>keel db ensure</c> and
/// <c>keel migrate status</c>.
/// </summary>
public static partial class KeelCommands
{
    /// <summary>
    /// The environment for the host builder of <c>keel dev</c> / <c>keel doctor</c>: <c>Development</c> (so appsettings.Development.json and
    /// its <c>Keel:Dev</c> section are read) unless <c>ASPNETCORE_ENVIRONMENT</c> / <c>DOTNET_ENVIRONMENT</c> chose one; null otherwise.
    /// </summary>
    public static string? DevEnvironmentName(string[] args) =>
        args is ["keel", "dev" or "doctor", ..] && DevLoop.ChildEnvironment().Count > 0 ? "Development" : null;

    private static async Task<int> DevAsync(string[] args, ModelRegistry registry, IKeelSettings settings, TextWriter output, CancellationToken ct)
    {
        var flags = DevFlags.Parse(args);
        var cwd = Environment.CurrentDirectory;
        var options = DevOptions.FromSettings(settings, cwd);
        var model = DevModelState.Inspect(registry, options.DatabaseDirectory);
        var self = DevSelf.Current();
        var dotnet = DevSelf.DotnetHost();
        var npm = OperatingSystem.IsWindows() ? "npm.cmd" : "npm";
        var steps = DevPlan.Build(options, flags, model, dotnet, npm);
        if (flags.DryRun)
        {
            await output.WriteLineAsync(DevPlan.Render(steps, options, flags, self.Display(cwd)));
            return 0;
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        void OnCancel(object? sender, ConsoleCancelEventArgs e)
        {
            if (stop.IsCancellationRequested) return; // a second Ctrl+C terminates at once
            e.Cancel = true;
            stop.Cancel();
        }
        Console.CancelKeyPress += OnCancel;
        using var term = TryRegister(PosixSignal.SIGTERM, stop);
        try
        {
            var console = new DevConsole(output, ReferenceEquals(output, Console.Out) && DevConsole.ColorEnabled());
            using var keelOutput = new DevConsoleWriter(console, "keel");
            var loop = new DevLoop(SystemDevProcessRunner.Instance, console, new DevHooks
            {
                Keel = (a, c) => RunAsync(["keel", .. a], registry, settings, keelOutput, c),
                Self = self,
                Dotnet = dotnet,
                Npm = npm,
                WatchRebuild = DevRebuildWatcher.Watch,
            });
            return await loop.RunAsync(steps, options, flags, model, stop.Token);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            await output.WriteLineAsync("keel dev: stopped.");
            return 0;
        }
        finally
        {
            Console.CancelKeyPress -= OnCancel;
        }
    }

    private static async Task<int> DoctorAsync(string[] args, ModelRegistry registry, IKeelSettings settings, TextWriter output, CancellationToken ct)
    {
        var flags = DevFlags.Parse(args);
        var options = DevOptions.FromSettings(settings, Environment.CurrentDirectory);
        var model = DevModelState.Inspect(registry, options.DatabaseDirectory);
        var checks = await new DevDoctor(SystemDevProcessRunner.Instance).CheckAsync(options, flags, model, DevSelf.DotnetHost(),
            OperatingSystem.IsWindows() ? "npm.cmd" : "npm", ct);
        await output.WriteLineAsync($"keel doctor: {options.ProjectName} ({options.ProjectDirectory})");
        await output.WriteLineAsync(DevDoctor.Render(checks));
        return checks.Any(c => c.Status == DevCheckStatus.Error) ? 1 : 0;
    }

    private static PosixSignalRegistration? TryRegister(PosixSignal signal, CancellationTokenSource stop)
    {
        try
        {
            return PosixSignalRegistration.Create(signal, context =>
            {
                context.Cancel = true;
                stop.Cancel();
            });
        }
        catch (PlatformNotSupportedException)
        {
            return null;
        }
    }

    /// <summary><c>keel db ensure</c>: creates the database of <c>ConnectionStrings:KeelOwner</c> when missing, connected as
    /// <c>ConnectionStrings:KeelAdmin</c> to the maintenance database <c>postgres</c>. Never drops or alters anything.</summary>
    private static async Task EnsureDatabaseAsync(IKeelSettings settings, TextWriter output, CancellationToken ct)
    {
        var database = new NpgsqlConnectionStringBuilder(Required(settings, KeelSettings.Keys.OwnerConnectionString)).Database is { Length: > 0 } d
            ? d : throw new CommandException($"'{KeelSettings.Keys.OwnerConnectionString}' has no Database.");
        if (database.Length > 63 || database.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '_' or '-')))
            throw new CommandException($"Database name '{database}' must consist of ASCII letters, digits, '_' and '-' (max 63).");
        var admin = new NpgsqlConnectionStringBuilder(Required(settings, KeelSettings.Keys.AdminConnectionString)) { Database = "postgres" };
        await using var dataSource = new NpgsqlSlimDataSourceBuilder(admin.ConnectionString).EnableTransportSecurity().Build();
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var exists = new NpgsqlCommand("SELECT 1 FROM pg_database WHERE datname = $1", connection);
        exists.Parameters.Add(new NpgsqlParameter<string> { TypedValue = database });
        if (await exists.ExecuteScalarAsync(ct) is not null)
        {
            await output.WriteLineAsync($"Database {database} exists.");
            return;
        }
        try
        {
            await MigrationRunner.Execute(connection, null, $"CREATE DATABASE \"{database}\"", ct);
            await output.WriteLineAsync($"Created database {database}.");
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.DuplicateDatabase)
        {
            await output.WriteLineAsync($"Database {database} exists.");
        }
    }

    /// <summary><c>keel migrate status</c>: compares the model with <c>snapshot.json</c> (files only) and names the pending statements.</summary>
    private static async Task MigrateStatusAsync(ModelRegistry registry, string databaseDirectory, TextWriter output)
    {
        await output.WriteLineAsync("Database directory: " + databaseDirectory);
        if (!File.Exists(Path.Combine(databaseDirectory, MigrationFiles.SnapshotFile))) throw new CommandException(NoHistory(databaseDirectory));
        var plan = MigrationDiffer.Diff(MigrationFiles.ReadSnapshot(databaseDirectory), PgSchemaBuilder.Build(registry));
        if (plan.IsEmpty)
        {
            await output.WriteLineAsync("The model matches " + MigrationFiles.SnapshotFile + ".");
            return;
        }
        await output.WriteLineAsync(new DevModelState(true, plan.Statements.Count, plan.Destructive.Count).Describe(databaseDirectory));
        foreach (var statement in plan.Statements.Concat(plan.Destructive.Select(s => "(destructive) " + s)).Take(20))
        {
            var line = statement.ReplaceLineEndings(" ");
            await output.WriteLineAsync("  " + (line.Length > 160 ? line[..160] + "…" : line));
        }
        await output.WriteLineAsync("Review the change, then run `keel migrate diff <name>`.");
    }
}
