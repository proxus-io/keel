using Keel.Runtime.Query;
using Npgsql;
using NpgsqlTypes;

namespace Keel.Data.Postgres.Settings;

/// <summary>
/// <c>keel.user_device</c>: the IANA zone of a user's last browser (tenant RLS plus the owner policy, so a context always states the
/// user). The zone serves work done on the user's behalf without a browser. Writes are idempotent upserts that touch the row only when
/// the zone changed; callers validate the zone first.
/// </summary>
public sealed class PgDeviceZoneStore(KeelPostgresDataSource dataSource)
{
    private const string Table = "keel.user_device";

    /// <summary>The stored zone of the context's user, or null.</summary>
    public async Task<string?> GetAsync(CriteriaContext ctx, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (ctx.UserId == Guid.Empty) return null;
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(dataSource.ContextCommand(ctx));
        batch.BatchCommands.Add(Command($"SELECT time_zone FROM {Table} WHERE tenant_id = $1 AND user_id = $2", ctx));
        await using var reader = await batch.ExecuteReaderAsync(ct);
        await reader.NextResultAsync(ct);
        return await reader.ReadAsync(ct) ? reader.GetString(0) : null;
    }

    /// <summary>Stores <paramref name="zone"/> for the context's user (no write when it is already stored).</summary>
    public async Task SaveAsync(CriteriaContext ctx, string zone, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentException.ThrowIfNullOrWhiteSpace(zone);
        if (ctx.UserId == Guid.Empty || zone.Length > 64) return;
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(dataSource.ContextCommand(ctx));
        var upsert = Command($"""
            INSERT INTO {Table} AS d (tenant_id, user_id, time_zone) VALUES ($1, $2, $3)
            ON CONFLICT (tenant_id, user_id) DO UPDATE SET time_zone = EXCLUDED.time_zone, updated_at = now()
            WHERE d.time_zone IS DISTINCT FROM EXCLUDED.time_zone
            """, ctx);
        upsert.Parameters.Add(new NpgsqlParameter<string> { TypedValue = zone, NpgsqlDbType = NpgsqlDbType.Text });
        batch.BatchCommands.Add(upsert);
        await batch.ExecuteNonQueryAsync(ct);
    }

    private static NpgsqlBatchCommand Command(string sql, CriteriaContext ctx)
    {
        var command = new NpgsqlBatchCommand(sql);
        command.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = ctx.TenantId, NpgsqlDbType = NpgsqlDbType.Uuid });
        command.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = ctx.UserId, NpgsqlDbType = NpgsqlDbType.Uuid });
        return command;
    }
}
