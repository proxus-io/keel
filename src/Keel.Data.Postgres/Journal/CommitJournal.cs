using System.Collections.Frozen;
using System.Diagnostics;
using System.Text;
using Keel.Events;
using Keel.Metadata;
using Keel.Runtime.Audit;
using Keel.Runtime.Live;
using Npgsql;
using NpgsqlTypes;

namespace Keel.Data.Postgres;

/// <summary>
/// Writes the audit trail and the transactional outbox inside a session's commit transaction (one extra round trip, after the
/// object writes and before COMMIT): <list type="number">
/// <item><c>INSERT INTO keel.audit_head (tenant) ON CONFLICT DO NOTHING</c> when there are audit rows;</item>
/// <item>outbox rows, one per (event, subscribed consumer) — no subscribers, no rows;</item>
/// <item>the audit rows, one statement (= one hash-chain block) per ≤ <see cref="BlockSize"/> rows: a CTE advances the tenant's
/// head under its row lock (block order = commit order per tenant) and inserts the rows with their row hash and the block's chain hash.</item>
/// </list>
/// Any failure fails the commit: audit is never best effort. Audited: <see cref="AuditPolicy.IsAudited"/> entities and the aggregated
/// parts of audited owners (unless <c>[Audited(false)]</c>); part rows carry the owner as root so the owner's history includes them.
/// Trusted raw paths (<see cref="KeelRepository"/>, the executor's direct insert/update/delete methods) are not audited (known gap).
/// </summary>
public sealed partial class CommitJournal
{
    public const int BlockSize = 400;
    private const int OutboxChunk = 1000;
    public static readonly CommitJournal None = new(null, AuditPolicy.Default, OutboxRoutes.Empty, auditEnabled: false);

    private readonly FrozenSet<string> _audited;
    private readonly FrozenDictionary<string, (string OwnerId, int InverseIndex)> _roots;

    public CommitJournal(ModelRegistry? registry, AuditPolicy audit, OutboxRoutes routes, bool auditEnabled = true)
    {
        Routes = routes;
        Audit = audit;
        var audited = new HashSet<string>(StringComparer.Ordinal);
        var roots = new Dictionary<string, (string, int)>(StringComparer.Ordinal);
        if (registry is not null && auditEnabled)
        {
            foreach (var e in registry.Entities.Where(audit.IsAudited)) audited.Add(e.Id);
            foreach (var owner in registry.Entities)
            {
                foreach (var c in owner.Collections.Where(c => c.IsAggregated && c.InverseMember is not null))
                {
                    var part = registry.Get(c.ElementEntityId);
                    if (part.FindMember(c.InverseMember!) is not { } inverse) continue;
                    roots.TryAdd(part.Id, (owner.Id, inverse.Index));
                    if (audited.Contains(owner.Id) && part.Audit != AuditMode.Off && part.Kind == EntityKind.Entity) audited.Add(part.Id);
                }
            }
        }
        _audited = audited.ToFrozenSet(StringComparer.Ordinal);
        _roots = roots.ToFrozenDictionary(StringComparer.Ordinal);
    }

    /// <summary>How long a detached file is kept before its <c>file.detached</c> cleanup event is due (<c>Keel:Files:DetachedGraceHours</c>).</summary>
    public TimeSpan FileDetachedGrace { get; init; } = TimeSpan.FromHours(24);

    public AuditPolicy Audit { get; }
    public OutboxRoutes Routes { get; }
    public OutboxSignal Signal { get; } = new();

    public bool IsAudited(EntityDescriptor entity) => _audited.Contains(entity.Id);

    /// <summary>
    /// The commands for a commit (empty when nothing applies), whether outbox rows are among them, and the real-time change batch
    /// (<see cref="Live"/>; with <see cref="LiveTransport.Postgres"/> its NOTIFY commands are part of <c>Commands</c>).
    /// </summary>
    internal (List<NpgsqlBatchCommand> Commands, bool Outbox, LiveBatch? Live) Build(KeelSession session, IReadOnlyList<KeelSession.Work> work,
        IReadOnlyList<PendingAudit> pending, IReadOnlyList<LiveLink> links)
    {
        var commands = new List<NpgsqlBatchCommand>();
        var tenant = session.User.TenantId;
        var rows = AuditRows(session, work, pending);
        if (rows.Count > 0)
        {
            var head = new NpgsqlBatchCommand("INSERT INTO keel.audit_head (tenant_id) VALUES ($1) ON CONFLICT DO NOTHING");
            head.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = tenant, NpgsqlDbType = NpgsqlDbType.Uuid });
            commands.Add(head);
        }
        var events = Events(session, work, rows);
        for (var i = 0; i < events.Count; i += OutboxChunk) commands.Add(OutboxInsert(tenant, session.User.UserId, events.Skip(i).Take(OutboxChunk).ToList()));
        var live = LiveBatchOf(session, work, links);
        if (live is not null && Live == LiveTransport.Postgres) commands.AddRange(NotifyCommands(live));
        for (var i = 0; i < rows.Count; i += BlockSize) commands.Add(AuditInsert(tenant, rows.Skip(i).Take(BlockSize).ToList()));
        return (commands, events.Count > 0, live);
    }

    private List<(AuditRow Row, byte[] Hash)> AuditRows(KeelSession session, IReadOnlyList<KeelSession.Work> work, IReadOnlyList<PendingAudit> pending)
    {
        var rows = new List<(AuditRow, byte[])>();
        if (_audited.Count == 0 && !pending.Any(p => p.Entity is null)) return rows;
        var at = AuditHash.Truncate(session.Now);
        var trace = Activity.Current is { IdFormat: ActivityIdFormat.W3C } a ? a.TraceId.ToHexString() : null;
        var reason = session.Reason ?? session.AuditReason;
        var channel = session.AuditChannel;
        var user = session.User;
        void Add(string entityId, Guid objectId, AuditOp op, string changes, IReadOnlyList<Runtime.Query.TypedValue>? values)
        {
            string? rootEntity = null;
            Guid? rootId = null;
            if (values is not null && _roots.TryGetValue(entityId, out var root) && values[root.InverseIndex] is { IsNull: false } v
                && v.Type == DataType.Guid)
            {
                rootEntity = root.OwnerId;
                rootId = v.AsGuid;
            }
            var row = new AuditRow(user.TenantId, Guid.CreateVersion7(), at, user.UserId, user.UserName, op, entityId, objectId,
                rootEntity, rootId, changes, reason, trace, channel);
            rows.Add((row, AuditHash.Row(row)));
        }
        foreach (var w in work)
        {
            var entity = w.Entry.Entity;
            if (!_audited.Contains(entity.Id)) continue;
            var (op, before, after) = w.IsDelete ? (AuditOp.Delete, w.Before, (Runtime.Query.TypedValue[]?)null)
                : w.IsNew ? (AuditOp.Create, null, w.After ?? w.Values)
                : (AuditOp.Update, w.Before, w.After ?? w.Values);
            if (AuditDiff.Changes(entity, op, before, after) is { } changes) Add(entity.Id, w.Entry.Key, op, changes, after ?? before);
        }
        foreach (var p in pending)
        {
            if (p.Entity is null) Add(p.RawEntityId ?? throw new InvalidOperationException("A raw audit entry needs an entity id."), p.ObjectId, p.Op, p.Changes, null);
            else if (_audited.Contains(p.Entity.Id)) Add(p.Entity.Id, p.ObjectId, p.Op, p.Changes, null);
        }
        return rows;
    }

    private List<(string Consumer, string Topic, string Payload)> Events(KeelSession session, IReadOnlyList<KeelSession.Work> work,
        List<(AuditRow Row, byte[] Hash)> audit)
    {
        var events = new List<(string, string, string)>();
        if (Routes.IsEmpty) return events;
        foreach (var group in work.Where(w => w.IsNew || w.IsDelete || w.Write.Any(x => x))
                     .GroupBy(w => (w.Entry.Entity.Id, Op: w.IsDelete ? "delete" : w.IsNew ? "create" : "update")))
        {
            var consumers = Routes.EntityChanged(group.Key.Id).ToList();
            if (consumers.Count == 0) continue;
            var payload = Encoding.UTF8.GetString(new EntityChanged(group.Key.Id, group.Key.Op, [.. group.Select(w => w.Entry.Key)]).ToJson());
            foreach (var c in consumers) events.Add((c, KeelTopics.EntityChanged, payload));
        }
        var auditConsumers = Routes.Of(KeelTopics.Audit);
        if (audit.Count > 0 && auditConsumers.Count > 0)
        {
            var payload = AuditPayload.Write(audit.Select(a => (a.Row, a.Hash)));
            foreach (var c in auditConsumers) events.Add((c, KeelTopics.Audit, payload));
        }
        return events;
    }

    private static NpgsqlBatchCommand OutboxInsert(Guid tenant, Guid user, List<(string Consumer, string Topic, string Payload)> events)
    {
        var sql = new StringBuilder("INSERT INTO keel.outbox (tenant_id, consumer, topic, payload, user_id, trace_parent) VALUES ");
        var command = new NpgsqlBatchCommand();
        command.Parameters.Add(new NpgsqlParameter<Guid> { TypedValue = tenant, NpgsqlDbType = NpgsqlDbType.Uuid });
        command.Parameters.Add(user == Guid.Empty
            ? new NpgsqlParameter { Value = DBNull.Value, NpgsqlDbType = NpgsqlDbType.Uuid }
            : new NpgsqlParameter<Guid> { TypedValue = user, NpgsqlDbType = NpgsqlDbType.Uuid });
        command.Parameters.Add(Text(Activity.Current is { IdFormat: ActivityIdFormat.W3C } a ? a.Id : null));
        var n = 4;
        for (var i = 0; i < events.Count; i++)
        {
            if (i > 0) sql.Append(", ");
            sql.Append($"($1, ${n}, ${n + 1}, ${n + 2}, $2, $3)");
            command.Parameters.Add(Text(events[i].Consumer));
            command.Parameters.Add(Text(events[i].Topic));
            command.Parameters.Add(Text(events[i].Payload));
            n += 3;
        }
        command.CommandText = sql.ToString();
        return command;
    }

    private static NpgsqlBatchCommand AuditInsert(Guid tenant, List<(AuditRow Row, byte[] Hash)> rows)
    {
        var command = new NpgsqlBatchCommand();
        var p = command.Parameters;
        p.Add(new NpgsqlParameter<Guid> { TypedValue = tenant, NpgsqlDbType = NpgsqlDbType.Uuid });
        var concat = new byte[rows.Count * AuditHash.Size];
        for (var i = 0; i < rows.Count; i++) rows[i].Hash.CopyTo(concat, i * AuditHash.Size);
        p.Add(new NpgsqlParameter<byte[]> { TypedValue = concat, NpgsqlDbType = NpgsqlDbType.Bytea });
        var values = new StringBuilder();
        var n = 3;
        for (var i = 0; i < rows.Count; i++)
        {
            var (r, hash) = rows[i];
            if (i > 0) values.Append(", ");
            values.Append($"(${n}::uuid, ${n + 1}::timestamptz, ${n + 2}::uuid, ${n + 3}::text, ${n + 4}::smallint, ${n + 5}::text, ${n + 6}::uuid, "
                + $"${n + 7}::text, ${n + 8}::uuid, ${n + 9}::text, ${n + 10}::text, ${n + 11}::text, ${n + 12}::integer, ${n + 13}::bytea, ${n + 14}::text)");
            p.Add(new NpgsqlParameter<Guid> { TypedValue = r.Id, NpgsqlDbType = NpgsqlDbType.Uuid });
            p.Add(new NpgsqlParameter<DateTimeOffset> { TypedValue = r.At, NpgsqlDbType = NpgsqlDbType.TimestampTz });
            p.Add(new NpgsqlParameter<Guid> { TypedValue = r.UserId, NpgsqlDbType = NpgsqlDbType.Uuid });
            p.Add(Text(r.UserName));
            p.Add(new NpgsqlParameter<short> { TypedValue = (short)r.Op, NpgsqlDbType = NpgsqlDbType.Smallint });
            p.Add(Text(r.EntityId));
            p.Add(new NpgsqlParameter<Guid> { TypedValue = r.ObjectId, NpgsqlDbType = NpgsqlDbType.Uuid });
            p.Add(Text(r.RootEntityId));
            p.Add(r.RootId is { } root ? new NpgsqlParameter<Guid> { TypedValue = root, NpgsqlDbType = NpgsqlDbType.Uuid }
                : new NpgsqlParameter { Value = DBNull.Value, NpgsqlDbType = NpgsqlDbType.Uuid });
            p.Add(Text(r.Changes));
            p.Add(Text(r.Reason));
            p.Add(Text(r.TraceId));
            p.Add(new NpgsqlParameter<int> { TypedValue = i, NpgsqlDbType = NpgsqlDbType.Integer });
            p.Add(new NpgsqlParameter<byte[]> { TypedValue = hash, NpgsqlDbType = NpgsqlDbType.Bytea });
            p.Add(Text(r.Channel));
            n += 15;
        }
        command.CommandText =
            "WITH h AS (UPDATE keel.audit_head SET seq = seq + 1, hash = sha256(hash || $2::bytea), updated_at = now() WHERE tenant_id = $1 RETURNING seq, hash) " +
            "INSERT INTO keel.audit_log (tenant_id, id, at, user_id, user_name, op, entity_id, object_id, root_entity_id, root_id, changes, " +
            "reason, trace_id, block_seq, block_pos, row_hash, chain_hash, channel) " +
            "SELECT $1, v.id, v.at, v.user_id, v.user_name, v.op, v.entity_id, v.object_id, v.root_entity_id, v.root_id, v.changes, v.reason, " +
            "v.trace_id, h.seq, v.pos, v.rh, h.hash, v.channel FROM (VALUES " + values +
            ") AS v(id, at, user_id, user_name, op, entity_id, object_id, root_entity_id, root_id, changes, reason, trace_id, pos, rh, channel) CROSS JOIN h";
        return command;
    }

    private static NpgsqlParameter Text(string? value) => value is null
        ? new NpgsqlParameter { Value = DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text }
        : new NpgsqlParameter<string> { TypedValue = value, NpgsqlDbType = NpgsqlDbType.Text };
}
