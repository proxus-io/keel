using System.Buffers;
using Keel.Runtime.Audit;
using Keel.Runtime.Sql;

namespace Keel.Data.ClickHouse;

/// <summary>
/// Copy of the audit trail in ClickHouse (<c>Keel:Audit:ClickHouse</c>): table <c>keel_audit</c> (ReplacingMergeTree: an outbox retry
/// that re-inserts a block is deduplicated by the insert token and, eventually, by the sorting key). Block numbers and chain hashes stay
/// in PostgreSQL (the chain is verified there); the row hash is copied.
/// </summary>
public static class ClickHouseAuditSink
{
    public const string Table = "keel_audit";

    public static readonly string[] Columns =
        ["tenant_id", "id", "at", "user_id", "user_name", "op", "entity_id", "object_id", "root_entity_id", "root_id", "changes", "reason", "trace_id", "row_hash"];

    /// <summary>DDL of <c>keel_audit</c> (run by <c>keel ch apply</c> when <c>Keel:Audit:ClickHouse</c> is true).</summary>
    public static IReadOnlyList<string> Statements(string? hostUser = null)
    {
        var list = new List<string>
        {
            "CREATE TABLE IF NOT EXISTS keel_audit (tenant_id UUID, id UUID, at DateTime64(6, 'UTC'), user_id UUID, user_name String, " +
            "op LowCardinality(String), entity_id LowCardinality(String), object_id UUID, root_entity_id LowCardinality(String), " +
            "root_id Nullable(UUID), changes String, reason Nullable(String), trace_id String, row_hash FixedString(32)) " +
            "ENGINE = ReplacingMergeTree ORDER BY (tenant_id, entity_id, object_id, at, id) PARTITION BY toYYYYMM(at) " +
            "SETTINGS non_replicated_deduplication_window = " + ClickHouseDdl.DeduplicationWindow.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        if (hostUser is not null)
        {
            var u = ClickHouseDialect.Instance.Quote(hostUser);
            list.Add($"GRANT SELECT, INSERT ON keel_audit TO {u}");
            list.Add($"CREATE ROW POLICY OR REPLACE {ClickHouseDialect.Instance.Quote(ClickHouseTenantPolicy.PolicyName)} ON keel_audit AS PERMISSIVE " +
                     $"FOR SELECT USING {ClickHouseTenantPolicy.Filter} TO {u}");
        }
        return list;
    }

    /// <summary>RowBinary of the rows (columns in <see cref="Columns"/> order).</summary>
    public static byte[] Encode(IEnumerable<(AuditRow Row, byte[] Hash)> rows)
    {
        var w = new ArrayBufferWriter<byte>(1024);
        foreach (var (r, hash) in rows)
        {
            RowBinary.WriteUuid(w, r.TenantId);
            RowBinary.WriteUuid(w, r.Id);
            RowBinary.WriteInt64(w, (r.At.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) / 10);
            RowBinary.WriteUuid(w, r.UserId);
            RowBinary.WriteString(w, r.UserName);
            RowBinary.WriteString(w, HistoryJson.OpName(r.Op));
            RowBinary.WriteString(w, r.EntityId);
            RowBinary.WriteUuid(w, r.ObjectId);
            RowBinary.WriteString(w, r.RootEntityId ?? "");
            if (r.RootId is { } root) { RowBinary.WriteByte(w, 0); RowBinary.WriteUuid(w, root); } else RowBinary.WriteByte(w, 1);
            RowBinary.WriteString(w, r.Changes);
            if (r.Reason is { } reason) { RowBinary.WriteByte(w, 0); RowBinary.WriteString(w, reason); } else RowBinary.WriteByte(w, 1);
            RowBinary.WriteString(w, r.TraceId ?? "");
            hash.AsSpan(0, 32).CopyTo(w.GetSpan(32));
            w.Advance(32);
        }
        return w.WrittenSpan.ToArray();
    }

    public static Task InsertAsync(ClickHouseClient client, IReadOnlyList<(AuditRow Row, byte[] Hash)> rows, string deduplicationToken,
        CancellationToken cancellationToken) =>
        client.InsertRowBinaryAsync(Table, Columns, Encode(rows), deduplicationToken, cancellationToken);
}
