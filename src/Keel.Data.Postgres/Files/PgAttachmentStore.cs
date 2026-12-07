using Keel.Runtime.Query;
using Npgsql;
using NpgsqlTypes;

namespace Keel.Data.Postgres.Files;

/// <summary>An attachment as listed (<c>keel.attachment</c> joined with its attached <c>keel.file</c>; never the bytes).</summary>
public sealed record StoredAttachment(Guid Id, string FileName, string ContentType, long Size, byte[] Sha256, DateTimeOffset CreatedAt,
    Guid CreatedBy, string CreatedByName);

/// <summary>
/// Reads of <c>keel.attachment</c> (adding and removing run in a <see cref="KeelSession"/>, see <c>KeelSession.Attachments</c>). Every
/// call is one batch led by the tenant command (RLS) and states <c>tenant_id</c>, the owner entity and the owner id explicitly; only rows
/// whose file is still attached to exactly that owner are returned. Callers check the owner object's permissions first.
/// </summary>
public sealed class PgAttachmentStore(KeelPostgresDataSource dataSource)
{
    /// <summary>The <c>owner_member</c> of the <c>keel.file</c> rows of attachments.</summary>
    public const string OwnerMember = "$attachments";

    /// <summary>Largest number of rows a list returns (the model caps attachments per object at 1000).</summary>
    public const int MaxList = 1000;

    internal const string Select =
        "SELECT a.id, f.file_name, f.content_type, f.size, f.sha256, a.created_at, a.created_by, a.created_by_name " +
        "FROM keel.attachment a JOIN keel.file f ON f.tenant_id = a.tenant_id AND f.id = a.id " +
        "WHERE a.tenant_id = $1 AND a.entity_id = $2 AND a.owner_id = $3 AND f.state = 1 AND f.owner_entity_id = $2 AND f.owner_id = $3 " +
        "AND f.owner_member = '" + OwnerMember + "'";

    /// <summary>The attachments of one object, oldest first.</summary>
    public Task<List<StoredAttachment>> ListAsync(CriteriaContext ctx, string entityId, Guid ownerId, CancellationToken ct = default) =>
        ReadAsync(ctx, Select + " ORDER BY a.created_at, a.id LIMIT " + MaxList, entityId, ownerId, null, ct);

    /// <summary>One attachment of the object, else null (missing, another object's, another tenant's: all the same).</summary>
    public async Task<StoredAttachment?> GetAsync(CriteriaContext ctx, string entityId, Guid ownerId, Guid id, CancellationToken ct = default) =>
        (await ReadAsync(ctx, Select + " AND a.id = $4", entityId, ownerId, id, ct)).FirstOrDefault();

    /// <summary>Number of attachments of the object (a pre-check before an upload; the session re-counts under the owner's row lock).</summary>
    public async Task<int> CountAsync(CriteriaContext ctx, string entityId, Guid ownerId, CancellationToken ct = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(dataSource.ContextCommand(ctx));
        batch.BatchCommands.Add(CountCommand(ctx.TenantId, entityId, ownerId));
        await using var reader = await batch.ExecuteReaderAsync(ct);
        await reader.NextResultAsync(ct);
        return await reader.ReadAsync(ct) ? (int)reader.GetInt64(0) : 0;
    }

    internal static NpgsqlBatchCommand CountCommand(Guid tenant, string entityId, Guid ownerId)
    {
        var command = new NpgsqlBatchCommand("SELECT count(*) FROM keel.attachment WHERE tenant_id = $1 AND entity_id = $2 AND owner_id = $3");
        command.Parameters.Add(PgFileStore.Uuid(tenant));
        command.Parameters.Add(PgFileStore.Text(entityId));
        command.Parameters.Add(PgFileStore.Uuid(ownerId));
        return command;
    }

    private async Task<List<StoredAttachment>> ReadAsync(CriteriaContext ctx, string sql, string entityId, Guid ownerId, Guid? id,
        CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(dataSource.ContextCommand(ctx));
        batch.BatchCommands.Add(Command(sql, ctx.TenantId, entityId, ownerId, id));
        await using var reader = await batch.ExecuteReaderAsync(ct);
        await reader.NextResultAsync(ct);
        var rows = new List<StoredAttachment>();
        while (await reader.ReadAsync(ct)) rows.Add(Read(reader));
        return rows;
    }

    internal static NpgsqlBatchCommand Command(string sql, Guid tenant, string entityId, Guid ownerId, Guid? id)
    {
        var command = new NpgsqlBatchCommand(sql);
        command.Parameters.Add(PgFileStore.Uuid(tenant));
        command.Parameters.Add(PgFileStore.Text(entityId));
        command.Parameters.Add(PgFileStore.Uuid(ownerId));
        if (id is { } value) command.Parameters.Add(PgFileStore.Uuid(value));
        return command;
    }

    internal static StoredAttachment Read(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetInt64(3), r.GetFieldValue<byte[]>(4), r.GetFieldValue<DateTimeOffset>(5),
        r.GetGuid(6), r.GetString(7));

    internal static NpgsqlParameter Long(long value) => new NpgsqlParameter<long> { TypedValue = value, NpgsqlDbType = NpgsqlDbType.Bigint };
}
