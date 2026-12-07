using System.Runtime.InteropServices;
using Keel.Data.Postgres.Migrations;
using Npgsql;

namespace Keel.Tooling;

/// <summary>
/// Deployment commands: <c>keel version</c> (also <c>--version</c>) prints the build's informational version, and
/// <c>keel migrate pending</c> compares the migration files with <c>keel_meta.keel_migrations</c> of the database (owner role):
/// exit 0 when every file is applied, 3 when files are pending (run <c>keel migrate apply</c>), 4 when the database has applied
/// migrations this build does not know (the database is ahead: an older binary after a newer release).
/// </summary>
public static partial class KeelCommands
{
    /// <summary>The informational version of this build (<c>Version</c> or <c>-p:InformationalVersion</c>, plus <c>+commit</c>).</summary>
    public static string Version => KeelBuildInfo.InformationalVersion;

    private static async Task VersionAsync(TextWriter output) =>
        await output.WriteLineAsync($"keel {Version} (.NET {Environment.Version}, {RuntimeInformation.RuntimeIdentifier})");

    private static async Task<int> MigratePendingAsync(IKeelSettings settings, string databaseDirectory, TextWriter output, CancellationToken ct)
    {
        await output.WriteLineAsync("Database directory: " + databaseDirectory);
        var folder = Path.Combine(databaseDirectory, MigrationFiles.MigrationsFolder);
        if (!Directory.Exists(folder)) throw new CommandException(NoHistory(databaseDirectory));
        var files = Directory.GetFiles(folder, "*.sql").Select(Path.GetFileNameWithoutExtension).OfType<string>().Order(StringComparer.Ordinal).ToList();
        var applied = new HashSet<string>(StringComparer.Ordinal);
        await using (var dataSource = new NpgsqlSlimDataSourceBuilder(Required(settings, KeelSettings.Keys.OwnerConnectionString))
                         .EnableTransportSecurity().Build())
        await using (var connection = await dataSource.OpenConnectionAsync(ct))
        {
            await using var exists = new NpgsqlCommand($"SELECT to_regclass('{MigrationRunner.HistoryTable}') IS NOT NULL", connection);
            if (await exists.ExecuteScalarAsync(ct) is true)
            {
                await using var command = new NpgsqlCommand($"SELECT id FROM {MigrationRunner.HistoryTable}", connection);
                await using var reader = await command.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct)) applied.Add(reader.GetFieldValue<string>(0));
            }
        }
        var pending = files.Where(f => !applied.Contains(f)).ToList();
        var unknown = applied.Where(a => !files.Contains(a)).Order(StringComparer.Ordinal).ToList();
        await output.WriteLineAsync($"Applied: {applied.Count - unknown.Count} of {files.Count} migration file(s).");
        foreach (var id in pending) await output.WriteLineAsync("  pending: " + id);
        foreach (var id in unknown) await output.WriteLineAsync("  unknown to this build (database is ahead): " + id);
        if (unknown.Count > 0) return 4;
        if (pending.Count > 0) { await output.WriteLineAsync("Run `keel migrate apply`."); return 3; }
        await output.WriteLineAsync("The database is up to date.");
        return 0;
    }
}
