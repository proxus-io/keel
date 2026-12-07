using Keel.Runtime.Query;
using Npgsql;

namespace Keel.Data.Postgres.Alarms;

public sealed partial class PgAlarmStore
{
    /// <summary>At most this many tenants are evaluated per pass (the directory is read in this order: oldest first).</summary>
    public const int MaxTenants = 10_000;

    /// <summary>
    /// The non-suspended tenants of the user directory (<c>keel.tenants</c>), read across the tenant boundary through the read-only operator
    /// policy (transaction-local <c>app.operator</c>), for the alarm evaluator only.
    /// </summary>
    public async Task<List<Guid>> TenantsAsync(CancellationToken ct = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using var batch = new NpgsqlBatch(connection, transaction);
        batch.BatchCommands.Add(new NpgsqlBatchCommand(
            "SELECT set_config('app.tenant_id', '', true), set_config('app.user_id', '00000000-0000-0000-0000-000000000000', true), set_config('app.operator', 'on', true)"));
        batch.BatchCommands.Add(new NpgsqlBatchCommand(
            $"SELECT tenant_id FROM keel.tenants WHERE NOT suspended ORDER BY created_at, tenant_id LIMIT {MaxTenants}"));
        var tenants = new List<Guid>();
        await using (var reader = await batch.ExecuteReaderAsync(ct))
        {
            await reader.NextResultAsync(ct);
            while (await reader.ReadAsync(ct)) tenants.Add(reader.GetGuid(0));
        }
        await transaction.CommitAsync(ct);
        return tenants;
    }

    /// <summary>The stored (or loaded) member values of a session object (message placeholders, criteria checks).</summary>
    public static IReadOnlyList<TypedValue> Values(SessionEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry.Stored ?? entry.Baseline;
    }
}
