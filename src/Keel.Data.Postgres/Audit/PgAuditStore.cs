using Keel.Runtime.Audit;
using Keel.Runtime.Query;
using Npgsql;
using NpgsqlTypes;

namespace Keel.Data.Postgres;

/// <summary>Reads <c>keel.audit_log</c> through the application role (tenant RLS + explicit tenant predicate).</summary>
public sealed partial class PostgresExecutor
{
    private const string AuditColumns =
        "id, at, user_id, user_name, op, entity_id, object_id, root_entity_id, root_id, changes, reason, trace_id, block_seq, block_pos, channel";

    /// <summary>
    /// History rows of one object and of its aggregated parts (rows whose root is the object), newest first, before
    /// <paramref name="before"/> (exclusive), at most <paramref name="take"/>.
    /// </summary>
    public async Task<List<AuditRecord>> ReadHistoryAsync(CriteriaContext context, string entityId, Guid objectId,
        (DateTimeOffset At, long BlockSeq, int BlockPos)? before, int take, CancellationToken cancellationToken = default)
    {
        await using var connection = await DataSource.OpenConnectionAsync(cancellationToken);
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(DataSource.ContextCommand(context));
        var sql = "SELECT " + AuditColumns + " FROM keel.audit_log WHERE tenant_id = $1 AND ((entity_id = $2 AND object_id = $3) OR " +
                  "(root_entity_id = $2 AND root_id = $3))" + (before is null ? "" : " AND (at, block_seq, block_pos) < ($4, $5, $6)") +
                  " ORDER BY at DESC, block_seq DESC, block_pos DESC LIMIT " + Math.Clamp(take, 1, 1000);
        var command = new NpgsqlBatchCommand(sql);
        command.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = context.TenantId, NpgsqlDbType = NpgsqlDbType.Uuid });
        command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = entityId, NpgsqlDbType = NpgsqlDbType.Text });
        command.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = objectId, NpgsqlDbType = NpgsqlDbType.Uuid });
        if (before is { } b)
        {
            command.Parameters.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = b.At, NpgsqlDbType = NpgsqlDbType.TimestampTz });
            command.Parameters.Add(new NpgsqlParameter<long> { TypedValue = b.BlockSeq, NpgsqlDbType = NpgsqlDbType.Bigint });
            command.Parameters.Add(new NpgsqlParameter<int> { TypedValue = b.BlockPos, NpgsqlDbType = NpgsqlDbType.Integer });
        }
        batch.BatchCommands.Add(command);
        await using var reader = await batch.ExecuteReaderAsync(cancellationToken);
        await reader.NextResultAsync(cancellationToken);
        var rows = new List<AuditRecord>();
        while (await reader.ReadAsync(cancellationToken)) rows.Add(ReadAuditRecord(reader, 0));
        return rows;
    }

    internal static AuditRecord ReadAuditRecord(NpgsqlDataReader r, int o) => new(
        r.GetFieldValue<Guid>(o), r.GetFieldValue<DateTimeOffset>(o + 1), r.GetFieldValue<Guid>(o + 2), r.GetFieldValue<string>(o + 3),
        (AuditOp)r.GetFieldValue<short>(o + 4), r.GetFieldValue<string>(o + 5), r.GetFieldValue<Guid>(o + 6),
        r.IsDBNull(o + 7) ? null : r.GetFieldValue<string>(o + 7), r.IsDBNull(o + 8) ? null : r.GetFieldValue<Guid>(o + 8),
        r.GetFieldValue<string>(o + 9), r.IsDBNull(o + 10) ? null : r.GetFieldValue<string>(o + 10),
        r.IsDBNull(o + 11) ? null : r.GetFieldValue<string>(o + 11), r.GetFieldValue<long>(o + 12), r.GetFieldValue<int>(o + 13),
        r.IsDBNull(o + 14) ? null : r.GetFieldValue<string>(o + 14));
}
