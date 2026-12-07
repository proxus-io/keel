using System.Text;
using Keel.Runtime.Diagnostics;
using Keel.Runtime.Live;
using Npgsql;
using NpgsqlTypes;

namespace Keel.Data.Postgres;

/// <summary>A many-to-many link change recorded by <see cref="KeelSession.LinkAsync(SessionEntry, string, IEnumerable{Guid}, bool, CancellationToken)"/>.</summary>
internal readonly record struct LiveLink(string EntityId, Guid OwnerId, string Collection);

/// <summary>
/// Real-time change events of a commit (<c>GET /api/events</c>): one <see cref="LiveBatch"/> per commit, grouped by (entity, operation,
/// changed member set). With <see cref="LiveTransport.Postgres"/> the batch is sent with <c>SELECT pg_notify(channel, payload)</c> inside
/// the commit transaction — PostgreSQL delivers it only on COMMIT, to every listening node, so a rolled-back unit of work emits
/// nothing. With <see cref="LiveTransport.Local"/> the session publishes the batch to <see cref="LocalSink"/> after COMMIT.
/// Rows written but unchanged produce nothing. Trusted raw paths (<see cref="KeelRepository"/>, executor mutations) emit nothing
/// (known gap, as for audit).
/// </summary>
public sealed partial class CommitJournal
{
    /// <summary>How change events are produced (<c>Keel:Live:Transport</c>); <see cref="LiveTransport.Off"/> by default.</summary>
    public LiveTransport Live { get; init; }

    /// <summary>The NOTIFY channel (<c>Keel:Live:Channel</c>); NOTIFY is per database, so hosts on other databases never hear it.</summary>
    public string LiveChannel { get; init; } = "keel_live";

    /// <summary>Groups with more ids become entity-wide (<c>Keel:Live:MaxIdsPerEvent</c>).</summary>
    public int LiveMaxIds { get; init; } = 100;

    /// <summary>The in-process subscriber hub for <see cref="LiveTransport.Local"/>.</summary>
    public ILiveSink? LocalSink { get; set; }

    /// <summary>The change batch of a commit, or null (transport off, nothing changed).</summary>
    internal LiveBatch? LiveBatchOf(KeelSession session, IReadOnlyList<KeelSession.Work> work, IReadOnlyList<LiveLink> links)
    {
        if (Live == LiveTransport.Off) return null;
        var groups = new Dictionary<(string Entity, LiveOp Op, string Members, string? Collection), Pending>();
        void Add(string entity, LiveOp op, int[] members, string? collection, Guid id, long? version)
        {
            var key = (entity, op, string.Join(',', members), collection);
            if (!groups.TryGetValue(key, out var g)) groups[key] = g = new Pending(members);
            if (g.Seen.Add(id))
            {
                g.Ids.Add(id);
                g.Versions?.Add(version ?? 0);
                if (version is null) g.Versions = null;
            }
        }
        foreach (var w in work)
        {
            var entity = w.Entry.Entity;
            if (w.IsDelete) { Add(entity.Id, LiveOp.Delete, [], null, w.Entry.Key, null); continue; }
            if (w.IsNew) { Add(entity.Id, LiveOp.Create, [], null, w.Entry.Key, w.Version); continue; }
            var stored = w.After ?? w.Values;
            var changed = new List<int>();
            for (var i = 0; i < entity.Members.Count; i++)
                if (w.Write[i] && !w.Before[i].Equals(stored[i])) changed.Add(i);
            if (changed.Count > 0) Add(entity.Id, LiveOp.Update, [.. changed], null, w.Entry.Key, w.Version);
        }
        foreach (var link in links) Add(link.EntityId, LiveOp.Link, [], link.Collection, link.OwnerId, null);
        if (groups.Count == 0) return null;
        var result = new List<LiveGroup>(groups.Count);
        foreach (var ((entity, op, _, collection), g) in groups)
        {
            var wide = g.Ids.Count > LiveMaxIds;
            var versions = wide || op is LiveOp.Delete or LiveOp.Link ? null : g.Versions;
            result.Add(new LiveGroup(entity, op, wide ? null : g.Ids, versions, g.Members, collection));
        }
        return new LiveBatch(session.User.TenantId, session.User.UserId, result);
    }

    /// <summary>One <c>SELECT pg_notify($1, $2)</c> per payload chunk (each below PostgreSQL's 8000-byte limit).</summary>
    internal IEnumerable<NpgsqlBatchCommand> NotifyCommands(LiveBatch batch)
    {
        foreach (var payload in LiveCodec.Encode(batch))
        {
            if (KeelInstrumentation.LiveNotifyBytes.Enabled) KeelInstrumentation.LiveNotifyBytes.Record(Encoding.UTF8.GetByteCount(payload));
            var command = new NpgsqlBatchCommand("SELECT pg_notify($1, $2)");
            command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = LiveChannel, NpgsqlDbType = NpgsqlDbType.Text });
            command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = payload, NpgsqlDbType = NpgsqlDbType.Text });
            yield return command;
        }
    }

    private sealed class Pending(int[] members)
    {
        public readonly int[] Members = members;
        public readonly List<Guid> Ids = [];
        public readonly HashSet<Guid> Seen = [];
        public List<long>? Versions = [];
    }
}
