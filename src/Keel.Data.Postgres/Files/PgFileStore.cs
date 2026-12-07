using Keel.Runtime.Query;
using Npgsql;
using NpgsqlTypes;

namespace Keel.Data.Postgres.Files;

/// <summary>States of a <c>keel.file</c> row.</summary>
public enum FileState : short { Pending = 0, Attached = 1, Detached = 2, Quarantined = 3 }

/// <summary>A <c>keel.file</c> row (never the bytes).</summary>
public sealed record StoredFile(Guid Id, string FileName, string ContentType, long Size, byte[] Sha256, FileState State, short Scan,
    DateTimeOffset CreatedAt, Guid CreatedBy, string? OwnerEntityId, Guid? OwnerId, string? OwnerMember);

/// <summary>A new upload: its metadata after the blob was stored, sniffed and scanned.</summary>
public sealed record NewFile(Guid Id, string FileName, string ContentType, long Size, byte[] Sha256, short Scan);

/// <summary>Topics of the file cleanup events written to <c>keel.outbox</c>; the payload is <c>{"fileId":"…"}</c>.</summary>
public static class FileTopics
{
    /// <summary>A pending upload reached its time to live (written with the upload, delayed by <c>available_at</c>).</summary>
    public const string Expire = "file.expire";
    /// <summary>An attached file was replaced, cleared or its owner deleted (delayed by the detach grace period).</summary>
    public const string Detached = "file.detached";

    public static string Payload(Guid fileId) => "{\"fileId\":\"" + fileId.ToString("D") + "\"}";
}

/// <summary>
/// Data access for <c>keel.file</c>. Every call is one <see cref="NpgsqlBatch"/> led by the tenant command (RLS), and every statement also
/// states <c>tenant_id</c> explicitly. Callers decide permissions; this store only scopes by tenant and, for pending files, by uploader.
/// </summary>
public sealed class PgFileStore(KeelPostgresDataSource dataSource)
{
    private const string Columns = "id, file_name, content_type, size, sha256, state, scan, created_at, created_by, owner_entity_id, owner_id, owner_member";

    /// <summary>Inserts a pending file of the context's user and, per consumer, its delayed <see cref="FileTopics.Expire"/> event.</summary>
    public async Task InsertPendingAsync(CriteriaContext ctx, NewFile file, IReadOnlyList<string> expireConsumers, TimeSpan ttl,
        CancellationToken ct = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(dataSource.ContextCommand(ctx));
        var insert = new NpgsqlBatchCommand(
            "INSERT INTO keel.file (tenant_id, id, file_name, content_type, size, sha256, state, scan, created_at, created_by) " +
            "VALUES ($1, $2, $3, $4, $5, $6, 0, $7, now(), $8)");
        insert.Parameters.Add(Uuid(ctx.TenantId));
        insert.Parameters.Add(Uuid(file.Id));
        insert.Parameters.Add(Text(file.FileName));
        insert.Parameters.Add(Text(file.ContentType));
        insert.Parameters.Add(new NpgsqlParameter<long> { TypedValue = file.Size, NpgsqlDbType = NpgsqlDbType.Bigint });
        insert.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = file.Sha256, NpgsqlDbType = NpgsqlDbType.Bytea });
        insert.Parameters.Add(new NpgsqlParameter<short> { TypedValue = file.Scan, NpgsqlDbType = NpgsqlDbType.Smallint });
        insert.Parameters.Add(Uuid(ctx.UserId));
        batch.BatchCommands.Add(insert);
        foreach (var consumer in expireConsumers) batch.BatchCommands.Add(OutboxEvent(ctx.TenantId, consumer, FileTopics.Expire, file.Id, ttl));
        await batch.ExecuteNonQueryAsync(ct);
    }

    /// <summary>The context user's own pending upload, else null (someone else's, attached, missing: all the same).</summary>
    public async Task<StoredFile?> GetOwnPendingAsync(CriteriaContext ctx, Guid id, CancellationToken ct = default) =>
        (await ReadAsync(ctx, $"SELECT {Columns} FROM keel.file WHERE tenant_id = $1 AND id = $2 AND state = 0 AND created_by = $3",
            [Uuid(id), Uuid(ctx.UserId)], ct)).FirstOrDefault();

    /// <summary>The file when it is attached to exactly (entity, owner, member), else null.</summary>
    public async Task<StoredFile?> GetAttachedAsync(CriteriaContext ctx, Guid id, string entityId, Guid ownerId, string member,
        CancellationToken ct = default) =>
        (await ReadAsync(ctx, $"SELECT {Columns} FROM keel.file WHERE tenant_id = $1 AND id = $2 AND state = 1 " +
            "AND owner_entity_id = $3 AND owner_id = $4 AND owner_member = $5",
            [Uuid(id), Text(entityId), Uuid(ownerId), Text(member)], ct)).FirstOrDefault();

    /// <summary>The files among <paramref name="ids"/> attached to (entity, owner) — the <c>$files</c> metadata of a GET.</summary>
    public async Task<List<StoredFile>> ListAttachedAsync(CriteriaContext ctx, string entityId, Guid ownerId, IReadOnlyList<Guid> ids,
        CancellationToken ct = default)
    {
        if (ids.Count == 0) return [];
        var placeholders = string.Join(", ", ids.Select((_, i) => "$" + (i + 4)));
        return await ReadAsync(ctx, $"SELECT {Columns} FROM keel.file WHERE tenant_id = $1 AND owner_entity_id = $2 AND owner_id = $3 " +
            $"AND state = 1 AND id IN ({placeholders})", [Text(entityId), Uuid(ownerId), .. ids.Select(Uuid)], ct);
    }

    /// <summary>Deletes the row when it is still pending or detached (an attached or referenced file is kept). True when deleted.</summary>
    public async Task<bool> DeleteUnusedAsync(CriteriaContext ctx, Guid id, CancellationToken ct = default)
    {
        try
        {
            return (await ReadAsync(ctx, $"DELETE FROM keel.file WHERE tenant_id = $1 AND id = $2 AND state IN (0, 2) RETURNING {Columns}",
                [Uuid(id)], ct)).Count > 0;
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            return false; // still referenced by an entity row (should not happen: the state says otherwise)
        }
    }

    /// <summary>
    /// The sweep of <c>keel files gc</c>: ids of pending files created before <paramref name="pendingBefore"/> and detached files
    /// detached before <paramref name="detachedBefore"/> (at most <paramref name="limit"/>), oldest first.
    /// </summary>
    public async Task<List<Guid>> ExpiredAsync(CriteriaContext ctx, DateTimeOffset pendingBefore, DateTimeOffset detachedBefore, int limit,
        CancellationToken ct = default) =>
        [.. (await ReadAsync(ctx, $"SELECT {Columns} FROM keel.file WHERE tenant_id = $1 AND " +
            "((state = 0 AND created_at < $2) OR (state = 2 AND detached_at < $3)) ORDER BY created_at LIMIT $4",
            [Time(pendingBefore), Time(detachedBefore), new NpgsqlParameter<int> { TypedValue = limit, NpgsqlDbType = NpgsqlDbType.Integer }],
            ct)).Select(f => f.Id)];

    /// <summary>A delayed outbox event about a file (<see cref="FileTopics"/>), due after <paramref name="delay"/>.</summary>
    public static NpgsqlBatchCommand OutboxEvent(Guid tenant, string consumer, string topic, Guid fileId, TimeSpan delay)
    {
        var command = new NpgsqlBatchCommand(
            "INSERT INTO keel.outbox (tenant_id, consumer, topic, payload, available_at) VALUES ($1, $2, $3, $4, now() + make_interval(secs => $5))");
        command.Parameters.Add(Uuid(tenant));
        command.Parameters.Add(Text(consumer));
        command.Parameters.Add(Text(topic));
        command.Parameters.Add(Text(FileTopics.Payload(fileId)));
        command.Parameters.Add(new NpgsqlParameter<double> { TypedValue = Math.Max(0, delay.TotalSeconds), NpgsqlDbType = NpgsqlDbType.Double });
        return command;
    }

    private async Task<List<StoredFile>> ReadAsync(CriteriaContext ctx, string sql, NpgsqlParameter[] parameters, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(dataSource.ContextCommand(ctx));
        var command = new NpgsqlBatchCommand(sql);
        command.Parameters.Add(Uuid(ctx.TenantId));
        foreach (var p in parameters) command.Parameters.Add(p);
        batch.BatchCommands.Add(command);
        await using var reader = await batch.ExecuteReaderAsync(ct);
        await reader.NextResultAsync(ct);
        var rows = new List<StoredFile>();
        while (await reader.ReadAsync(ct)) rows.Add(Read(reader));
        return rows;
    }

    internal static StoredFile Read(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetInt64(3), r.GetFieldValue<byte[]>(4), (FileState)r.GetInt16(5), r.GetInt16(6),
        r.GetFieldValue<DateTimeOffset>(7), r.GetGuid(8), r.IsDBNull(9) ? null : r.GetString(9), r.IsDBNull(10) ? null : r.GetGuid(10),
        r.IsDBNull(11) ? null : r.GetString(11));

    internal static NpgsqlParameter Uuid(Guid value) => new NpgsqlParameter<Guid> { TypedValue = value, NpgsqlDbType = NpgsqlDbType.Uuid };
    internal static NpgsqlParameter Text(string value) => new NpgsqlParameter<string> { TypedValue = value, NpgsqlDbType = NpgsqlDbType.Text };
    private static NpgsqlParameter Time(DateTimeOffset value) =>
        new NpgsqlParameter<DateTimeOffset> { TypedValue = value.ToUniversalTime(), NpgsqlDbType = NpgsqlDbType.TimestampTz };
}
