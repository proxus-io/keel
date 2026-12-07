using Keel.Runtime.Audit;
using Keel.Runtime.Query;
using Npgsql;
using NpgsqlTypes;

namespace Keel.Data.Postgres;

/// <summary>Outcome of <see cref="AuditVerifier"/> for one tenant.</summary>
public sealed record AuditVerifyResult(Guid TenantId, bool Ok, long Blocks, long Rows, string? Problem = null, long? Block = null, Guid? RowId = null);

/// <summary>
/// Verifies a tenant's audit hash chain: streams <c>keel.audit_log</c> ordered by (block_seq, block_pos), recomputes every row hash
/// and the chain from 32 zero bytes (or from the stored chain hash of block n−1), and compares the last block with
/// <c>keel.audit_head</c>. Detects edited rows, removed or reordered rows, block gaps and tail truncation (head ahead of the log).
/// </summary>
public static class AuditVerifier
{
    /// <summary>Verifies one tenant. With <paramref name="appRole"/> the tenant is set transaction-locally (RLS); an admin connection
    /// (bypassing RLS) may verify any tenant.</summary>
    public static async Task<AuditVerifyResult> VerifyAsync(NpgsqlDataSource dataSource, Guid tenant, long fromBlock = 1, bool appRole = true,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, cancellationToken);
        if (appRole)
        {
            await using var batch = new NpgsqlBatch(connection, transaction);
            batch.BatchCommands.Add(KeelPostgresDataSource.TenantCommand(new CriteriaContext(Guid.Empty, tenant, DateTimeOffset.UtcNow)));
            await batch.ExecuteNonQueryAsync(cancellationToken);
        }
        var previous = new byte[AuditHash.Size];
        if (fromBlock > 1)
        {
            await using var prev = Command(connection, transaction, "SELECT chain_hash FROM keel.audit_log WHERE tenant_id = $1 AND block_seq = $2 LIMIT 1", tenant, fromBlock - 1);
            if (await prev.ExecuteScalarAsync(cancellationToken) is not byte[] stored)
                return new AuditVerifyResult(tenant, false, 0, 0, $"block {fromBlock - 1} is missing", fromBlock - 1);
            previous = stored;
        }
        else fromBlock = 1;

        long blocks = 0, rows = 0, expected = fromBlock;
        await using (var command = Command(connection, transaction,
            "SELECT tenant_id, id, at, user_id, user_name, op, entity_id, object_id, root_entity_id, root_id, changes, reason, trace_id, " +
            "block_seq, block_pos, row_hash, chain_hash, channel FROM keel.audit_log WHERE tenant_id = $1 AND block_seq >= $2 ORDER BY block_seq, block_pos",
            tenant, fromBlock))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            long current = -1;
            var hashes = new List<byte[]>();
            byte[]? storedChain = null;
            Guid lastRow = Guid.Empty;
            AuditVerifyResult? CloseBlock()
            {
                if (current < 0) return null;
                var chain = AuditHash.Chain(previous, hashes);
                if (!chain.AsSpan().SequenceEqual(storedChain)) return new(tenant, false, blocks, rows, $"chain hash mismatch in block {current}", current, lastRow);
                previous = chain;
                blocks++;
                return null;
            }
            while (await reader.ReadAsync(cancellationToken))
            {
                var row = new AuditRow(reader.GetFieldValue<Guid>(0), reader.GetFieldValue<Guid>(1), reader.GetFieldValue<DateTimeOffset>(2),
                    reader.GetFieldValue<Guid>(3), reader.GetFieldValue<string>(4), (AuditOp)reader.GetFieldValue<short>(5),
                    reader.GetFieldValue<string>(6), reader.GetFieldValue<Guid>(7), reader.IsDBNull(8) ? null : reader.GetFieldValue<string>(8),
                    reader.IsDBNull(9) ? null : reader.GetFieldValue<Guid>(9), reader.GetFieldValue<string>(10),
                    reader.IsDBNull(11) ? null : reader.GetFieldValue<string>(11), reader.IsDBNull(12) ? null : reader.GetFieldValue<string>(12),
                    reader.IsDBNull(17) ? null : reader.GetFieldValue<string>(17));
                var seq = reader.GetFieldValue<long>(13);
                var pos = reader.GetFieldValue<int>(14);
                var rowHash = reader.GetFieldValue<byte[]>(15);
                var chainHash = reader.GetFieldValue<byte[]>(16);
                if (seq != current)
                {
                    if (CloseBlock() is { } failed) return failed;
                    if (seq != expected) return new(tenant, false, blocks, rows, $"block {expected} is missing (next is {seq})", expected, row.Id);
                    current = seq;
                    expected = seq + 1;
                    hashes.Clear();
                    storedChain = chainHash;
                }
                if (pos != hashes.Count) return new(tenant, false, blocks, rows, $"row position {hashes.Count} of block {seq} is missing or reordered", seq, row.Id);
                if (!chainHash.AsSpan().SequenceEqual(storedChain)) return new(tenant, false, blocks, rows, $"chain hash differs within block {seq}", seq, row.Id);
                if (!AuditHash.Row(row).AsSpan().SequenceEqual(rowHash)) return new(tenant, false, blocks, rows, $"row {row.Id} of block {seq} was modified", seq, row.Id);
                hashes.Add(rowHash);
                lastRow = row.Id;
                rows++;
            }
            if (CloseBlock() is { } last) return last;
        }

        await using var head = Command(connection, transaction, "SELECT seq, hash FROM keel.audit_head WHERE tenant_id = $1", tenant, null);
        await using var headReader = await head.ExecuteReaderAsync(cancellationToken);
        if (!await headReader.ReadAsync(cancellationToken))
            return blocks == 0 && fromBlock == 1 ? new(tenant, true, 0, 0) : new(tenant, false, blocks, rows, "the chain head is missing");
        var headSeq = headReader.GetFieldValue<long>(0);
        var headHash = headReader.GetFieldValue<byte[]>(1);
        if (headSeq > expected - 1) return new(tenant, false, blocks, rows, $"head is ahead of the log (head block {headSeq}, last block {expected - 1})", expected);
        if (headSeq < expected - 1) return new(tenant, false, blocks, rows, $"the log is ahead of the head (head block {headSeq})", headSeq + 1);
        if (!headHash.AsSpan().SequenceEqual(previous)) return new(tenant, false, blocks, rows, "head hash differs from the last block", headSeq);
        return new(tenant, true, blocks, rows);
    }

    /// <summary>Tenants with an audit chain (admin connection: RLS bypassed).</summary>
    public static async Task<List<Guid>> TenantsAsync(NpgsqlDataSource admin, CancellationToken cancellationToken = default)
    {
        await using var connection = await admin.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand("SELECT tenant_id FROM keel.audit_head ORDER BY tenant_id", connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var result = new List<Guid>();
        while (await reader.ReadAsync(cancellationToken)) result.Add(reader.GetFieldValue<Guid>(0));
        return result;
    }

    private static NpgsqlCommand Command(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, Guid tenant, long? block)
    {
        var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = tenant, NpgsqlDbType = NpgsqlDbType.Uuid });
        if (block is { } b) command.Parameters.Add(new NpgsqlParameter<long> { TypedValue = b, NpgsqlDbType = NpgsqlDbType.Bigint });
        return command;
    }
}
