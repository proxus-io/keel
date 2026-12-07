using Keel.Runtime.Query;
using Npgsql;
using NpgsqlTypes;

namespace Keel.Data.Postgres.Import;

/// <summary>Status of an import job (<c>keel.import.status</c>).</summary>
public enum ImportStatus : short { Uploaded = 0, Previewed = 1, Committing = 2, Committed = 3, Interrupted = 4 }

/// <summary>A <c>keel.import</c> row (never the bytes).</summary>
public sealed record ImportJob(Guid Id, Guid CreatedBy, string EntityId, string FileName, short Format, long Size, byte[] Sha256, string Parse,
    ImportStatus Status, int Previews, string? Hash, DateTimeOffset? PreviewedAt, string? Report, string? Result, DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt, DateTimeOffset? CommittedAt);

/// <summary>A new upload, stored in the blob store under its id.</summary>
public sealed record NewImport(Guid Id, string EntityId, string FileName, short Format, long Size, byte[] Sha256, string Parse);

/// <summary>Topic of the delayed cleanup event of an import (payload <c>{"importId":"…"}</c>).</summary>
public static class ImportTopics
{
    public const string Expire = "import.expire";
    public static string Payload(Guid id) => "{\"importId\":\"" + id.ToString("D") + "\"}";
}

/// <summary>
/// Data access for <c>keel.import</c>. Every call is one <see cref="NpgsqlBatch"/> led by the tenant command (RLS) and every statement
/// states <c>tenant_id</c>; every user-facing query also states <c>created_by = user</c> and <c>expires_at &gt; now()</c>, so another
/// tenant's, another user's, an expired and a missing job are all the same "null" (404).
/// </summary>
public sealed class PgImportStore(KeelPostgresDataSource dataSource)
{
    private const string Columns = "id, created_by, entity_id, file_name, format, size, sha256, parse::text, status, previews, hash, previewed_at, " +
        "report::text, result::text, created_at, expires_at, committed_at";
    private const string Own = "tenant_id = $1 AND id = $2 AND created_by = $3 AND expires_at > now()";

    /// <summary>Inserts the job of the context's user and, per consumer, its delayed <see cref="ImportTopics.Expire"/> event.</summary>
    public async Task InsertAsync(CriteriaContext ctx, NewImport job, IReadOnlyList<string> expireConsumers, TimeSpan ttl, CancellationToken ct = default)
    {
        var insert = new NpgsqlBatchCommand(
            "INSERT INTO keel.import (tenant_id, id, created_by, entity_id, file_name, format, size, sha256, parse, status, created_at, expires_at) " +
            "VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9::jsonb, 0, now(), now() + make_interval(secs => $10))");
        insert.Parameters.Add(Uuid(ctx.TenantId));
        insert.Parameters.Add(Uuid(job.Id));
        insert.Parameters.Add(Uuid(ctx.UserId));
        insert.Parameters.Add(Text(job.EntityId));
        insert.Parameters.Add(Text(job.FileName));
        insert.Parameters.Add(new NpgsqlParameter<short> { TypedValue = job.Format, NpgsqlDbType = NpgsqlDbType.Smallint });
        insert.Parameters.Add(new NpgsqlParameter<long> { TypedValue = job.Size, NpgsqlDbType = NpgsqlDbType.Bigint });
        insert.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = job.Sha256, NpgsqlDbType = NpgsqlDbType.Bytea });
        insert.Parameters.Add(Text(job.Parse));
        insert.Parameters.Add(Seconds(ttl));
        var commands = new List<NpgsqlBatchCommand> { insert };
        foreach (var consumer in expireConsumers)
        {
            var e = new NpgsqlBatchCommand("INSERT INTO keel.outbox (tenant_id, consumer, topic, payload, available_at) " +
                "VALUES ($1, $2, $3, $4, now() + make_interval(secs => $5))");
            e.Parameters.Add(Uuid(ctx.TenantId));
            e.Parameters.Add(Text(consumer));
            e.Parameters.Add(Text(ImportTopics.Expire));
            e.Parameters.Add(Text(ImportTopics.Payload(job.Id)));
            e.Parameters.Add(Seconds(ttl));
            commands.Add(e);
        }
        await ExecuteAsync(ctx, commands, ct);
    }

    /// <summary>The context user's own, unexpired job, else null.</summary>
    public async Task<ImportJob?> GetOwnAsync(CriteriaContext ctx, Guid id, CancellationToken ct = default) =>
        (await ReadAsync(ctx, $"SELECT {Columns} FROM keel.import WHERE {Own}", [Uuid(id), Uuid(ctx.UserId)], ct)).FirstOrDefault();

    /// <summary>Open (uploaded, previewed or committing) unexpired jobs of the context user.</summary>
    public async Task<int> CountPendingAsync(CriteriaContext ctx, CancellationToken ct = default) =>
        (await ScalarsAsync(ctx, "SELECT count(*)::int FROM keel.import WHERE tenant_id = $1 AND created_by = $2 AND expires_at > now() " +
            "AND status IN (0, 1, 2)", [Uuid(ctx.UserId)], ct)).FirstOrDefault();

    /// <summary>Deletes up to <paramref name="max"/> expired jobs of the context user; returns their ids (their blobs are deleted next).</summary>
    public async Task<List<Guid>> SweepExpiredOwnAsync(CriteriaContext ctx, int max, CancellationToken ct = default) =>
        await GuidsAsync(ctx, "DELETE FROM keel.import WHERE tenant_id = $1 AND id IN (SELECT id FROM keel.import WHERE tenant_id = $1 " +
            "AND created_by = $2 AND expires_at <= now() AND status <> 2 LIMIT $3) RETURNING id", [Uuid(ctx.UserId), Int(max)], ct);

    /// <summary>Stores new parse settings (inspect); the job needs a new preview.</summary>
    public async Task<bool> SaveParseAsync(CriteriaContext ctx, Guid id, string parse, CancellationToken ct = default) =>
        (await GuidsAsync(ctx, $"UPDATE keel.import SET parse = $4::jsonb, status = 0, hash = NULL, report = NULL WHERE {Own} " +
            "AND status IN (0, 1) RETURNING id", [Uuid(id), Uuid(ctx.UserId), Text(parse)], ct)).Count > 0;

    /// <summary>Counts a preview: false when the job is not previewable (committing / committed) or the preview limit is reached.</summary>
    public async Task<bool> BeginPreviewAsync(CriteriaContext ctx, Guid id, int maxPreviews, CancellationToken ct = default) =>
        (await GuidsAsync(ctx, $"UPDATE keel.import SET previews = previews + 1 WHERE {Own} AND status IN (0, 1, 4) AND previews < $4 RETURNING id",
            [Uuid(id), Uuid(ctx.UserId), Int(maxPreviews)], ct)).Count > 0;

    /// <summary>Stores a finished preview (status previewed, its hash and report).</summary>
    public async Task SavePreviewAsync(CriteriaContext ctx, Guid id, string hash, string report, CancellationToken ct = default) =>
        await GuidsAsync(ctx, $"UPDATE keel.import SET status = 1, hash = $4, previewed_at = now(), report = $5::jsonb WHERE {Own} " +
            "AND status IN (0, 1, 4) RETURNING id", [Uuid(id), Uuid(ctx.UserId), Text(hash), Text(report)], ct);

    /// <summary>
    /// Claims the job for a commit: previewed, the same hash and a preview younger than <paramref name="maxAge"/> ⇒ status committing and
    /// the preview report; otherwise null (the caller reads the job to tell which 409 applies). Two parallel claims: one wins.
    /// </summary>
    public async Task<string?> ClaimCommitAsync(CriteriaContext ctx, Guid id, string hash, TimeSpan maxAge, CancellationToken ct = default) =>
        (await TextsAsync(ctx, $"UPDATE keel.import SET status = 2 WHERE {Own} AND status = 1 AND hash = $4 " +
            "AND previewed_at > now() - make_interval(secs => $5) RETURNING report::text", [Uuid(id), Uuid(ctx.UserId), Text(hash), Seconds(maxAge)], ct))
            .FirstOrDefault();

    /// <summary>Progress of a commit, run inside the commit transaction of a batch (the job row matches the committed data).</summary>
    public static NpgsqlBatchCommand ProgressCommand(Guid tenant, Guid user, Guid id, string report, string result)
    {
        var c = new NpgsqlBatchCommand("UPDATE keel.import SET report = $4::jsonb, result = $5::jsonb WHERE tenant_id = $1 AND id = $2 AND created_by = $3");
        c.Parameters.Add(Uuid(tenant));
        c.Parameters.Add(Uuid(id));
        c.Parameters.Add(Uuid(user));
        c.Parameters.Add(Text(report));
        c.Parameters.Add(Text(result));
        return c;
    }

    /// <summary>Final status of a run (committed, interrupted, or back to previewed after a rolled-back all-or-nothing).</summary>
    public async Task FinishAsync(CriteriaContext ctx, Guid id, ImportStatus status, string? report, string? result, CancellationToken ct = default) =>
        await GuidsAsync(ctx, "UPDATE keel.import SET status = $4, report = coalesce($5::jsonb, report), result = coalesce($6::jsonb, result), " +
            $"committed_at = CASE WHEN $4 = 3 THEN now() ELSE committed_at END WHERE {Own} RETURNING id",
            [Uuid(id), Uuid(ctx.UserId), new NpgsqlParameter<short> { TypedValue = (short)status, NpgsqlDbType = NpgsqlDbType.Smallint },
                NullableText(report), NullableText(result)], ct);

    /// <summary>Deletes the user's own job unless it is committing; true when deleted.</summary>
    public async Task<bool> DeleteOwnAsync(CriteriaContext ctx, Guid id, CancellationToken ct = default) =>
        (await GuidsAsync(ctx, "DELETE FROM keel.import WHERE tenant_id = $1 AND id = $2 AND created_by = $3 AND status <> 2 RETURNING id",
            [Uuid(id), Uuid(ctx.UserId)], ct)).Count > 0;

    /// <summary>System cleanup (expiry event): deletes the job whatever its owner, unless a commit is running and not yet expired.</summary>
    public async Task<bool> DeleteExpiredAsync(CriteriaContext ctx, Guid id, CancellationToken ct = default) =>
        (await GuidsAsync(ctx, "DELETE FROM keel.import WHERE tenant_id = $1 AND id = $2 AND expires_at <= now() + interval '1 minute' RETURNING id",
            [Uuid(id)], ct)).Count > 0;

    private async Task ExecuteAsync(CriteriaContext ctx, List<NpgsqlBatchCommand> commands, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(dataSource.ContextCommand(ctx));
        foreach (var c in commands) batch.BatchCommands.Add(c);
        await batch.ExecuteNonQueryAsync(ct);
    }

    private async Task<List<T>> QueryAsync<T>(CriteriaContext ctx, string sql, NpgsqlParameter[] parameters, Func<NpgsqlDataReader, T> read,
        CancellationToken ct)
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
        var rows = new List<T>();
        while (await reader.ReadAsync(ct)) rows.Add(read(reader));
        return rows;
    }

    private Task<List<ImportJob>> ReadAsync(CriteriaContext ctx, string sql, NpgsqlParameter[] p, CancellationToken ct) => QueryAsync(ctx, sql, p, Read, ct);
    private Task<List<Guid>> GuidsAsync(CriteriaContext ctx, string sql, NpgsqlParameter[] p, CancellationToken ct) => QueryAsync(ctx, sql, p, r => r.GetGuid(0), ct);
    private Task<List<int>> ScalarsAsync(CriteriaContext ctx, string sql, NpgsqlParameter[] p, CancellationToken ct) => QueryAsync(ctx, sql, p, r => r.GetInt32(0), ct);
    private Task<List<string?>> TextsAsync(CriteriaContext ctx, string sql, NpgsqlParameter[] p, CancellationToken ct) =>
        QueryAsync(ctx, sql, p, r => r.IsDBNull(0) ? null : r.GetString(0), ct);

    private static ImportJob Read(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetInt16(4), r.GetInt64(5), r.GetFieldValue<byte[]>(6), r.GetString(7),
        (ImportStatus)r.GetInt16(8), r.GetInt32(9), r.IsDBNull(10) ? null : r.GetString(10),
        r.IsDBNull(11) ? null : r.GetFieldValue<DateTimeOffset>(11), r.IsDBNull(12) ? null : r.GetString(12),
        r.IsDBNull(13) ? null : r.GetString(13), r.GetFieldValue<DateTimeOffset>(14), r.GetFieldValue<DateTimeOffset>(15),
        r.IsDBNull(16) ? null : r.GetFieldValue<DateTimeOffset>(16));

    private static NpgsqlParameter Uuid(Guid value) => new NpgsqlParameter<Guid> { TypedValue = value, NpgsqlDbType = NpgsqlDbType.Uuid };
    private static NpgsqlParameter Text(string value) => new NpgsqlParameter<string> { TypedValue = value, NpgsqlDbType = NpgsqlDbType.Text };
    private static NpgsqlParameter NullableText(string? value) => value is null
        ? new NpgsqlParameter { Value = DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text } : Text(value);
    private static NpgsqlParameter Int(int value) => new NpgsqlParameter<int> { TypedValue = value, NpgsqlDbType = NpgsqlDbType.Integer };
    private static NpgsqlParameter Seconds(TimeSpan value) =>
        new NpgsqlParameter<double> { TypedValue = Math.Max(0, value.TotalSeconds), NpgsqlDbType = NpgsqlDbType.Double };
}
