using System.Globalization;
using Keel.Data.Postgres;
using Npgsql;

namespace Keel.Tooling;

/// <summary><c>keel audit …</c> and <c>keel outbox …</c>.</summary>
public static partial class KeelCommands
{
    /// <summary>Exit code of <c>keel audit verify</c> when a chain is broken.</summary>
    public const int BrokenChainExitCode = 2;

    private static async Task<int> AuditAsync(string[] a, IKeelSettings settings, TextWriter output, CancellationToken ct)
    {
        switch (a)
        {
            case ["verify", "--all-tenants"]:
            {
                // Superuser connection: RLS is bypassed, every tenant's chain is visible.
                await using var admin = DataSource(settings, KeelSettings.Keys.AdminConnectionString);
                var broken = 0;
                var tenants = await AuditVerifier.TenantsAsync(admin, ct);
                foreach (var tenant in tenants)
                    if (!Report(await AuditVerifier.VerifyAsync(admin, tenant, 1, appRole: false, ct), output)) broken++;
                await output.WriteLineAsync($"{tenants.Count} tenant(s) verified, {broken} broken.");
                return broken == 0 ? 0 : BrokenChainExitCode;
            }
            case ["verify", "--tenant", var t, .. var more]:
            {
                if (!Guid.TryParse(t, out var tenant)) throw new CommandException($"'{t}' is not a tenant id.");
                long from = 1;
                if (more is ["--from-block", var f])
                {
                    if (!long.TryParse(f, NumberStyles.None, CultureInfo.InvariantCulture, out from) || from < 1)
                        throw new CommandException("--from-block must be a positive number.");
                }
                else if (more.Length > 0) throw new CommandException("Unknown option: " + string.Join(' ', more));
                // The app role sees exactly the tenant's rows (RLS); the admin connection is the fallback when no app connection is set.
                var useApp = settings[KeelSettings.Keys.AppConnectionString] is { Length: > 0 };
                await using var source = DataSource(settings, useApp ? KeelSettings.Keys.AppConnectionString : KeelSettings.Keys.AdminConnectionString);
                return Report(await AuditVerifier.VerifyAsync(source, tenant, from, useApp, ct), output) ? 0 : BrokenChainExitCode;
            }
            case ["partitions", .. var more]:
            {
                var ahead = 3;
                if (more is ["--ahead", var n])
                {
                    if (!int.TryParse(n, NumberStyles.None, CultureInfo.InvariantCulture, out ahead) || ahead > 120)
                        throw new CommandException("--ahead must be 0..120.");
                }
                else if (more.Length > 0) throw new CommandException("Unknown option: " + string.Join(' ', more));
                await using var owner = DataSource(settings, KeelSettings.Keys.OwnerConnectionString);
                foreach (var line in await AuditPartitions.EnsureAsync(owner, DateTimeOffset.UtcNow, ahead, ct)) await output.WriteLineAsync(line);
                return 0;
            }
            default:
                await output.WriteLineAsync(Usage);
                return 1;
        }
    }

    private static bool Report(AuditVerifyResult r, TextWriter output)
    {
        output.WriteLine(r.Ok
            ? $"{r.TenantId}: OK ({r.Blocks} block(s), {r.Rows} row(s))"
            : $"{r.TenantId}: BROKEN — {r.Problem}" + (r.Block is { } b ? $" (block {b})" : "") + (r.RowId is { } id ? $" (row {id})" : ""));
        return r.Ok;
    }

    private static async Task<int> OutboxAsync(string[] a, IKeelSettings settings, TextWriter output, CancellationToken ct)
    {
        await using var source = DataSource(settings, KeelSettings.Keys.DispatcherConnectionString);
        var store = new PgOutboxStore(source);
        switch (a)
        {
            case ["list", .. var more] when more is [] or ["--dead"]:
            {
                var rows = await store.ListAsync(more is ["--dead"], 200, ct);
                foreach (var r in rows)
                    await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
                        $"{r.Id} tenant={r.TenantId} consumer={r.Consumer} topic={r.Topic} attempts={r.Attempts}{(r.Dead ? " DEAD" : "")} " +
                        $"created={r.CreatedAt:O} next={r.AvailableAt:O}{(r.LastError is { } e ? " error=" + OneLine(e) : "")}"));
                await output.WriteLineAsync($"{rows.Count} row(s).");
                return 0;
            }
            case ["retry", "--consumer", var consumer]:
                await output.WriteLineAsync($"{await store.RetryAsync(null, consumer, ct)} dead row(s) of '{consumer}' re-queued.");
                return 0;
            case ["retry", var id]:
                if (!Guid.TryParse(id, out var guid)) throw new CommandException($"'{id}' is not an outbox row id.");
                await output.WriteLineAsync($"{await store.RetryAsync(guid, null, ct)} dead row(s) re-queued.");
                return 0;
            case ["purge", "--consumer", var consumer]:
                await output.WriteLineAsync($"{await store.PurgeAsync(consumer, ct)} row(s) of '{consumer}' removed.");
                return 0;
            default:
                await output.WriteLineAsync(Usage);
                return 1;
        }
    }

    private static string OneLine(string s)
    {
        var line = s.ReplaceLineEndings(" ");
        return line.Length > 200 ? line[..200] + "…" : line;
    }

    private static NpgsqlDataSource DataSource(IKeelSettings settings, string key) =>
        new NpgsqlSlimDataSourceBuilder(Required(settings, key)).EnableTransportSecurity().Build();
}
