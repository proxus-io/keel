using Keel.Data.Postgres.Files;
using Keel.Metadata;
using Keel.Runtime.Files;
using Npgsql;

namespace Keel.Data.Postgres;

/// <summary>
/// The file step of a commit (<see cref="FileAttribute"/> members). Before validation, the files newly assigned to members are locked
/// (<c>SELECT … FOR UPDATE</c>, one statement per commit) and checked; a value is valid when the file is
/// <list type="bullet">
/// <item>pending and uploaded by the session user (any pending file for system sessions and values set by entity logic),</item>
/// <item>not quarantined or infected, of an accepted type (raster image for image members) and within the member's MaxBytes,</item>
/// <item>and not assigned twice in the commit.</item>
/// </list>
/// Anything else — missing, another tenant's, another user's, already attached — is the same member error <c>keel.file.invalid</c>
/// "The file does not exist." (no existence oracle). After the entity writes, in the journal batch: new values become attached to
/// (entity, key, member); replaced and cleared values, and the files of deleted objects, become detached, with a delayed
/// <see cref="FileTopics.Detached"/> outbox event per cleanup consumer (the file is removed after the grace period). Deleted owners of
/// <c>[Attachments]</c> entities lose their attachment rows and their files are detached the same way.
/// </summary>
internal sealed class FileLinks
{
    private readonly List<(KeelSession.Work Work, MemberDescriptor Member, Guid Id)> _attach = [];
    private readonly List<(KeelSession.Work Work, MemberDescriptor Member, Guid Id)> _detach = [];
    private readonly HashSet<(KeelSession.Work, int)> _invalid = [];
    /// <summary>Deleted owners of <c>[Attachments]</c> entities: their attachments are removed and the files detached.</summary>
    private readonly List<KeelSession.Work> _owners = [];

    /// <summary>The commit's file changes, or null when no file member changed.</summary>
    public static async ValueTask<FileLinks?> PrepareAsync(KeelSession session, List<KeelSession.Work> work, CancellationToken cancellationToken)
    {
        FileLinks? links = null;
        foreach (var w in work)
        {
            if (w.IsDelete && w.Entry.Entity.Attachments is not null) (links ??= new FileLinks())._owners.Add(w);
            foreach (var m in w.Entry.Entity.Members)
            {
                if (m.File is null) continue;
                Guid? old = w.IsNew ? null : AsGuid(w.Before[m.Index]);
                Guid? now = w.IsDelete ? null : AsGuid(w.Values[m.Index]);
                if (old == now) continue;
                links ??= new FileLinks();
                if (now is { } n) links._attach.Add((w, m, n));
                if (old is { } o) links._detach.Add((w, m, o));
            }
        }
        if (links is not null && links._attach.Count > 0) await links.CheckAsync(session, cancellationToken);
        return links;
    }

    /// <summary>File members of <paramref name="work"/> whose new value is not an attachable file.</summary>
    public IEnumerable<MemberDescriptor> Invalid(KeelSession.Work work)
    {
        foreach (var (w, m, _) in _attach)
            if (ReferenceEquals(w, work) && _invalid.Contains((w, m.Index))) yield return m;
    }

    private async ValueTask CheckAsync(KeelSession session, CancellationToken cancellationToken)
    {
        var ids = _attach.Select(a => a.Id).Distinct().ToList();
        var sql = "SELECT id, file_name, content_type, size, sha256, state, scan, created_at, created_by, owner_entity_id, owner_id, owner_member " +
            "FROM keel.file WHERE tenant_id = $1 AND id IN (" + string.Join(", ", ids.Select((_, i) => "$" + (i + 2))) + ") FOR UPDATE";
        var command = new NpgsqlBatchCommand(sql);
        command.Parameters.Add(PgFileStore.Uuid(session.User.TenantId));
        foreach (var id in ids) command.Parameters.Add(PgFileStore.Uuid(id));
        var files = new Dictionary<Guid, StoredFile>();
        foreach (var f in await session.ReadFilesAsync(command, cancellationToken)) files[f.Id] = f;
        var used = new HashSet<Guid>();
        foreach (var (w, m, id) in _attach)
        {
            var ok = files.TryGetValue(id, out var f) && used.Add(id) && f.State == FileState.Pending
                && (f.CreatedBy == session.User.UserId || session.IsSystem || w.Trusted[m.Index])
                && f.Scan != (short)FileScanResult.Infected
                && Fits(m.File!, f);
            if (!ok) _invalid.Add((w, m.Index));
        }
    }

    private static bool Fits(FileMemberDescriptor rules, StoredFile f) =>
        (rules.MaxBytes <= 0 || f.Size <= rules.MaxBytes)
        && (!rules.Image || ContentSniffer.IsRasterImage(f.ContentType))
        && ContentSniffer.Accepts(rules.Accept, f.ContentType, f.FileName);

    /// <summary>The attach / detach statements (and delayed cleanup events) of the commit, run after the entity writes.</summary>
    public List<NpgsqlBatchCommand> Commands(KeelSession session, CommitJournal journal)
    {
        var tenant = session.User.TenantId;
        var commands = new List<NpgsqlBatchCommand>();
        foreach (var (w, m, id) in _attach)
        {
            var c = new NpgsqlBatchCommand("UPDATE keel.file SET state = 1, owner_entity_id = $2, owner_id = $3, owner_member = $4, detached_at = NULL " +
                "WHERE tenant_id = $1 AND id = $5");
            c.Parameters.Add(PgFileStore.Uuid(tenant));
            c.Parameters.Add(PgFileStore.Text(w.Entry.Entity.Id));
            c.Parameters.Add(PgFileStore.Uuid(w.Entry.Key));
            c.Parameters.Add(PgFileStore.Text(m.Name));
            c.Parameters.Add(PgFileStore.Uuid(id));
            commands.Add(c);
        }
        var consumers = journal.Routes.Of(FileTopics.Detached);
        foreach (var (w, m, id) in _detach)
        {
            // Only a file attached to exactly this (entity, key, member) is detached; the event is written only when that happened.
            var update = "UPDATE keel.file SET state = 2, detached_at = now() WHERE tenant_id = $1 AND id = $2 AND state = 1 " +
                "AND owner_entity_id = $3 AND owner_id = $4 AND owner_member = $5 RETURNING id";
            var c = new NpgsqlBatchCommand(consumers.Count == 0 ? update :
                "WITH d AS (" + update + ") INSERT INTO keel.outbox (tenant_id, consumer, topic, payload, available_at) " +
                "SELECT $1, c.consumer, $6, $7, now() + make_interval(secs => $8) FROM d CROSS JOIN (VALUES " +
                string.Join(", ", consumers.Select((_, i) => "($" + (i + 9) + "::text)")) + ") AS c(consumer)");
            c.Parameters.Add(PgFileStore.Uuid(tenant));
            c.Parameters.Add(PgFileStore.Uuid(id));
            c.Parameters.Add(PgFileStore.Text(w.Entry.Entity.Id));
            c.Parameters.Add(PgFileStore.Uuid(w.Entry.Key));
            c.Parameters.Add(PgFileStore.Text(m.Name));
            if (consumers.Count > 0)
            {
                c.Parameters.Add(PgFileStore.Text(FileTopics.Detached));
                c.Parameters.Add(PgFileStore.Text(FileTopics.Payload(id)));
                c.Parameters.Add(new NpgsqlParameter<double> { TypedValue = Math.Max(0, journal.FileDetachedGrace.TotalSeconds), NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Double });
                foreach (var consumer in consumers) c.Parameters.Add(PgFileStore.Text(consumer));
            }
            commands.Add(c);
        }
        foreach (var w in _owners) commands.Add(DetachAttachments(tenant, w.Entry.Entity.Id, w.Entry.Key, consumers, journal.FileDetachedGrace));
        return commands;
    }

    /// <summary>Deletes the attachment rows of a deleted owner and detaches their files (with the delayed cleanup events).</summary>
    private static NpgsqlBatchCommand DetachAttachments(Guid tenant, string entityId, Guid ownerId, IReadOnlyList<string> consumers, TimeSpan grace)
    {
        var sql = "WITH a AS (DELETE FROM keel.attachment WHERE tenant_id = $1 AND entity_id = $2 AND owner_id = $3 RETURNING id), " +
            "d AS (UPDATE keel.file SET state = 2, detached_at = now() WHERE tenant_id = $1 AND state = 1 AND id IN (SELECT id FROM a) RETURNING id) ";
        var c = new NpgsqlBatchCommand(consumers.Count == 0 ? sql + "SELECT count(*) FROM d" :
            sql + "INSERT INTO keel.outbox (tenant_id, consumer, topic, payload, available_at) " +
            "SELECT $1, c.consumer, $4, '{\"fileId\":\"' || d.id::text || '\"}', now() + make_interval(secs => $5) FROM d CROSS JOIN (VALUES " +
            string.Join(", ", consumers.Select((_, i) => "($" + (i + 6) + "::text)")) + ") AS c(consumer)");
        c.Parameters.Add(PgFileStore.Uuid(tenant));
        c.Parameters.Add(PgFileStore.Text(entityId));
        c.Parameters.Add(PgFileStore.Uuid(ownerId));
        if (consumers.Count > 0)
        {
            c.Parameters.Add(PgFileStore.Text(FileTopics.Detached));
            c.Parameters.Add(new NpgsqlParameter<double> { TypedValue = Math.Max(0, grace.TotalSeconds), NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Double });
            foreach (var consumer in consumers) c.Parameters.Add(PgFileStore.Text(consumer));
        }
        return c;
    }

    /// <summary>Whether the commit wrote cleanup events (the dispatcher is pulsed).</summary>
    public bool WritesOutbox(CommitJournal journal) => (_detach.Count > 0 || _owners.Count > 0) && journal.Routes.Of(FileTopics.Detached).Count > 0;

    private static Guid? AsGuid(Runtime.Query.TypedValue v) => v.IsNull ? null : v.AsGuid;
}
