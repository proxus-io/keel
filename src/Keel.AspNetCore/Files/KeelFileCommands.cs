using System.Globalization;
using Keel.Data.Postgres;
using Keel.Data.Postgres.Files;
using Keel.Runtime.Files;
using Keel.Runtime.Query;
using Keel.Security;
using Npgsql;

namespace Keel.AspNetCore.Files;

/// <summary>
/// <c>keel files gc --tenant &lt;id&gt; | --all-tenants</c>: removes pending uploads older than <c>Keel:Files:PendingTtlHours</c> and
/// detached files older than <c>Keel:Files:DetachedGraceHours</c> (rows, then blobs) — the same rule as the outbox consumer
/// <see cref="FileCleanupHandler"/>, for hosts without the dispatcher. Runs as the application role (RLS, one tenant at a time);
/// <c>--all-tenants</c> lists the tenants with files through <c>ConnectionStrings:KeelAdmin</c> (superuser).
/// </summary>
public static class KeelFileCommands
{
    public const string Usage = "  keel files gc --tenant <id> | --all-tenants";
    private const int Batch = 500;

    /// <summary>Runs the command: -1 when <paramref name="args"/> is not a files command, 0 on success, 1 on failure.</summary>
    public static async Task<int> RunAsync(string[] args, KeelOptions options, Func<string, string?> settings, TextWriter output,
        CancellationToken ct = default)
    {
        if (args is not ["keel", "files", ..]) return -1;
        try
        {
            var tenants = new List<Guid>();
            switch (args[2..])
            {
                case ["gc", "--tenant", var t] when Guid.TryParse(t, out var tenant):
                    tenants.Add(tenant);
                    break;
                case ["gc", "--all-tenants"]:
                {
                    var admin = settings("ConnectionStrings:KeelAdmin") is { Length: > 0 } cs ? cs
                        : throw new InvalidOperationException("Missing setting 'ConnectionStrings:KeelAdmin'.");
                    await using var source = new NpgsqlSlimDataSourceBuilder(admin).EnableTransportSecurity().Build();
                    await using var command = source.CreateCommand("SELECT DISTINCT tenant_id FROM keel.file WHERE state IN (0, 2) ORDER BY 1");
                    await using var reader = await command.ExecuteReaderAsync(ct);
                    while (await reader.ReadAsync(ct)) tenants.Add(reader.GetGuid(0));
                    break;
                }
                default:
                    await output.WriteLineAsync("Usage:\n" + Usage);
                    return 1;
            }
            var app = options.PostgresConnectionString ?? throw new InvalidOperationException($"Missing setting '{KeelOptions.AppConnectionStringKey}'.");
            await using var dataSource = new KeelPostgresDataSource(app);
            var blobs = new FileSystemBlobStore(options.FilesRoot);
            var total = 0;
            foreach (var tenant in tenants)
            {
                var removed = await SweepAsync(new PgFileStore(dataSource), blobs, tenant, DateTimeOffset.UtcNow, options.FilesPendingTtl,
                    options.FilesDetachedGrace, ct);
                total += removed;
                await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"{tenant}: {removed} file(s) removed"));
            }
            await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"{tenants.Count} tenant(s), {total} file(s) removed."));
            return 0;
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            await output.WriteLineAsync("keel: " + ex.Message);
            return 1;
        }
    }

    /// <summary>Removes the tenant's expired pending and detached files; returns how many were removed.</summary>
    public static async Task<int> SweepAsync(PgFileStore store, IBlobStore blobs, Guid tenant, DateTimeOffset now, TimeSpan pendingTtl,
        TimeSpan detachedGrace, CancellationToken ct)
    {
        var ctx = CriteriaContext.For(new CurrentUser(Guid.Empty, tenant, "system", [Runtime.Security.SystemPermissions.RoleName]), now);
        var removed = 0;
        while (true)
        {
            var ids = await store.ExpiredAsync(ctx, now - pendingTtl, now - detachedGrace, Batch, ct);
            var progress = 0;
            foreach (var id in ids)
            {
                if (!await store.DeleteUnusedAsync(ctx, id, ct)) continue;
                await blobs.DeleteAsync(new BlobKey(tenant, id), ct);
                progress++;
            }
            removed += progress;
            if (ids.Count < Batch || progress == 0) return removed;
        }
    }
}
