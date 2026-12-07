using Keel.Data.Postgres.Files;
using Keel.Runtime;
using Npgsql;
using NpgsqlTypes;

namespace Keel.Data.Postgres;

public sealed partial class KeelSession
{
    /// <summary>The pseudo collection name of attachment changes in live events.</summary>
    public const string AttachmentsLiveName = PgAttachmentStore.OwnerMember;

    /// <summary>
    /// Adds an uploaded blob as an attachment of <paramref name="owner"/> (a stored object loaded for write, ideally locked with
    /// <c>forUpdate</c> so concurrent uploads count correctly): re-counts the owner's attachments in the transaction (400
    /// <c>keel.attachment.limit</c> at <paramref name="maxCount"/>), inserts the attached <c>keel.file</c> row and the
    /// <c>keel.attachment</c> row, and records the audit row (audited owners) and a live change. Written on <see cref="CommitAsync"/>.
    /// </summary>
    public async ValueTask<StoredAttachment> AddAttachmentAsync(SessionEntry owner, NewFile file, int maxCount, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(file);
        EnsureAttachmentOwner(owner);
        var tenant = User.TenantId;
        var (connection, transaction) = await BeginAsync(cancellationToken);
        long count;
        await using (var batch = new NpgsqlBatch(connection, transaction))
        {
            batch.BatchCommands.Add(PgAttachmentStore.CountCommand(tenant, owner.Entity.Id, owner.Key));
            count = (long)(await batch.ExecuteScalarAsync(cancellationToken) ?? 0L);
        }
        if (count >= maxCount) throw AttachmentLimit(maxCount);

        DateTimeOffset createdAt;
        await using (var batch = new NpgsqlBatch(connection, transaction))
        {
            var insertFile = new NpgsqlBatchCommand(
                "INSERT INTO keel.file (tenant_id, id, file_name, content_type, size, sha256, state, scan, created_at, created_by, " +
                "owner_entity_id, owner_id, owner_member) VALUES ($1, $2, $3, $4, $5, $6, 1, $7, now(), $8, $9, $10, $11)");
            insertFile.Parameters.Add(PgFileStore.Uuid(tenant));
            insertFile.Parameters.Add(PgFileStore.Uuid(file.Id));
            insertFile.Parameters.Add(PgFileStore.Text(file.FileName));
            insertFile.Parameters.Add(PgFileStore.Text(file.ContentType));
            insertFile.Parameters.Add(PgAttachmentStore.Long(file.Size));
            insertFile.Parameters.Add(new NpgsqlParameter<byte[]> { TypedValue = file.Sha256, NpgsqlDbType = NpgsqlDbType.Bytea });
            insertFile.Parameters.Add(new NpgsqlParameter<short> { TypedValue = file.Scan, NpgsqlDbType = NpgsqlDbType.Smallint });
            insertFile.Parameters.Add(PgFileStore.Uuid(User.UserId));
            insertFile.Parameters.Add(PgFileStore.Text(owner.Entity.Id));
            insertFile.Parameters.Add(PgFileStore.Uuid(owner.Key));
            insertFile.Parameters.Add(PgFileStore.Text(PgAttachmentStore.OwnerMember));
            batch.BatchCommands.Add(insertFile);
            var insert = new NpgsqlBatchCommand(
                "INSERT INTO keel.attachment (tenant_id, id, entity_id, owner_id, created_at, created_by, created_by_name) " +
                "VALUES ($1, $2, $3, $4, now(), $5, $6) RETURNING created_at");
            insert.Parameters.Add(PgFileStore.Uuid(tenant));
            insert.Parameters.Add(PgFileStore.Uuid(file.Id));
            insert.Parameters.Add(PgFileStore.Text(owner.Entity.Id));
            insert.Parameters.Add(PgFileStore.Uuid(owner.Key));
            insert.Parameters.Add(PgFileStore.Uuid(User.UserId));
            insert.Parameters.Add(PgFileStore.Text(UploaderName()));
            batch.BatchCommands.Add(insert);
            await using var reader = await batch.ExecuteReaderAsync(cancellationToken);
            // The file INSERT returns no rows; the attachment INSERT's RETURNING is the next result set.
            while (reader.FieldCount == 0 && await reader.NextResultAsync(cancellationToken)) { }
            if (!await reader.ReadAsync(cancellationToken)) throw new InvalidOperationException("The attachment row was not inserted.");
            createdAt = reader.GetFieldValue<DateTimeOffset>(0);
        }
        Record(owner, added: true, file.Id, file.FileName, file.Size);
        return new StoredAttachment(file.Id, file.FileName, file.ContentType, file.Size, file.Sha256, createdAt, User.UserId, UploaderName());
    }

    /// <summary>
    /// Removes attachment <paramref name="id"/> of <paramref name="owner"/> (loaded for write): deletes the row and detaches the file
    /// (state 2, a delayed <see cref="FileTopics.Detached"/> event per cleanup consumer: the bytes are removed after the grace period).
    /// Null when the object has no such attachment. Records the audit row and a live change.
    /// </summary>
    public async ValueTask<StoredAttachment?> RemoveAttachmentAsync(SessionEntry owner, Guid id, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(owner);
        EnsureAttachmentOwner(owner);
        var tenant = User.TenantId;
        var (connection, transaction) = await BeginAsync(cancellationToken);
        StoredAttachment? found = null;
        await using (var batch = new NpgsqlBatch(connection, transaction))
        {
            batch.BatchCommands.Add(PgAttachmentStore.Command(PgAttachmentStore.Select + " AND a.id = $4 FOR UPDATE OF a, f", tenant,
                owner.Entity.Id, owner.Key, id));
            await using var reader = await batch.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken)) found = PgAttachmentStore.Read(reader);
        }
        if (found is null) return null;
        var consumers = Executor.Journal.Routes.Of(FileTopics.Detached);
        await using (var batch = new NpgsqlBatch(connection, transaction))
        {
            var delete = new NpgsqlBatchCommand("DELETE FROM keel.attachment WHERE tenant_id = $1 AND id = $2 AND entity_id = $3 AND owner_id = $4");
            delete.Parameters.Add(PgFileStore.Uuid(tenant));
            delete.Parameters.Add(PgFileStore.Uuid(id));
            delete.Parameters.Add(PgFileStore.Text(owner.Entity.Id));
            delete.Parameters.Add(PgFileStore.Uuid(owner.Key));
            batch.BatchCommands.Add(delete);
            var detach = new NpgsqlBatchCommand("UPDATE keel.file SET state = 2, detached_at = now() WHERE tenant_id = $1 AND id = $2 AND state = 1");
            detach.Parameters.Add(PgFileStore.Uuid(tenant));
            detach.Parameters.Add(PgFileStore.Uuid(id));
            batch.BatchCommands.Add(detach);
            foreach (var consumer in consumers)
                batch.BatchCommands.Add(PgFileStore.OutboxEvent(tenant, consumer, FileTopics.Detached, id, Executor.Journal.FileDetachedGrace));
            await batch.ExecuteNonQueryAsync(cancellationToken);
        }
        Record(owner, added: false, found.Id, found.FileName, found.Size);
        return found;
    }

    private void EnsureAttachmentOwner(SessionEntry owner)
    {
        EnsureOpen();
        EnsureWritable();
        if (owner.Entity.Attachments is null) throw new ArgumentException($"'{owner.Entity.Id}' has no [Attachments].", nameof(owner));
        if (owner.State != SessionObjectState.Loaded)
            throw new InvalidOperationException("Attachments can be changed on stored, not deleted objects only.");
    }

    private void Record(SessionEntry owner, bool added, Guid id, string fileName, long size)
    {
        _pendingLive.Add(new LiveLink(owner.Entity.Id, owner.Key, AttachmentsLiveName));
        if (Executor.Journal.IsAudited(owner.Entity))
            _pendingAudit.Add(new PendingAudit(owner.Entity, owner.Key, added ? Runtime.Audit.AuditOp.Link : Runtime.Audit.AuditOp.Unlink,
                Runtime.Audit.AuditDiff.Attachment(added, id, fileName, size)));
    }

    private string UploaderName() => User.UserName.Length <= 200 ? User.UserName : User.UserName[..200];

    /// <summary>400 <c>keel.attachment.limit</c>: the object already has the largest allowed number of attachments.</summary>
    public static KeelQueryException AttachmentLimit(int maxCount) =>
        new(Runtime.I18n.TextSource.Format(Runtime.I18n.MessageCodes.Template(Runtime.I18n.MessageCodes.AttachmentLimit),
            [("max", maxCount.ToString(System.Globalization.CultureInfo.InvariantCulture))]))
        {
            Code = Runtime.I18n.MessageCodes.AttachmentLimit,
            Args = [new("max", maxCount.ToString(System.Globalization.CultureInfo.InvariantCulture))],
        };
}
