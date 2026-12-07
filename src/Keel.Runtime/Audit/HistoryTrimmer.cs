using System.Text.Json;
using Keel.Metadata;
using Keel.Runtime.Security;

namespace Keel.Runtime.Audit;

/// <summary>One stored audit row as read for the history API (hashes excluded).</summary>
public sealed record AuditRecord(Guid Id, DateTimeOffset At, Guid UserId, string UserName, AuditOp Op, string EntityId, Guid ObjectId,
    string? RootEntityId, Guid? RootId, string Changes, string? Reason, string? TraceId, long BlockSeq, int BlockPos, string? Channel = null);

/// <summary>A visible change: a member value change (raw JSON old/new, or <see cref="Masked"/>), a link change or an action.</summary>
public sealed record HistoryChange
{
    public MemberDescriptor? Member { get; init; }
    public string? Old { get; init; }
    public string? New { get; init; }
    public bool HasOld { get; init; }
    public bool HasNew { get; init; }
    public bool Masked { get; init; }
    public CollectionDescriptor? Collection { get; init; }
    public IReadOnlyList<Guid> Ids { get; init; } = [];
    /// <summary>An attachment added (<see cref="AttachmentAdded"/>) or removed: its file name.</summary>
    public string? Attachment { get; init; }
    public bool AttachmentAdded { get; init; }
}

/// <summary>A trimmed history entry.</summary>
public sealed record HistoryEntry(AuditRecord Record, EntityDescriptor Entity, string? ActionId, IReadOnlyList<HistoryChange> Changes);

/// <summary>
/// Trims audit rows for one caller (pure, no I/O):
/// <list type="bullet">
/// <item>the entry's entity (the object's, or the part's for aggregated parts) must be readable;</item>
/// <item>a member change is kept only when the member is readable — unreadable members are removed entirely (no "masked" marker,
/// so no existence oracle); <c>[Sensitive]</c> changes of readable members become <see cref="HistoryChange.Masked"/>;</item>
/// <item>link changes are kept when the element type is readable; actions when the caller may run (see) them; attachment changes
/// (<c>{"att":"add|remove","id","name"}</c>) when the caller may see the entity's attachments;</item>
/// <item>update, link and action entries left without visible changes are dropped;</item>
/// <item>members renamed since the row was written are found through <see cref="MemberDescriptor.RenamedFrom"/>; removed members are dropped.</item>
/// </list>
/// <see cref="References"/> collects the ids to resolve (readable reference targets and link elements) per target entity.
/// </summary>
public sealed class HistoryTrimmer(ModelRegistry registry, EffectivePermissions permissions)
{
    public Dictionary<string, HashSet<Guid>> References { get; } = new(StringComparer.Ordinal);

    public List<HistoryEntry> Trim(IEnumerable<AuditRecord> records)
    {
        var result = new List<HistoryEntry>();
        foreach (var r in records)
        {
            if (registry.Find(r.EntityId) is not { } entity) continue;
            var p = permissions.For(entity);
            if (!p.CanRead) continue;
            string? action = null;
            var changes = new List<HistoryChange>();
            using (var doc = JsonDocument.Parse(r.Changes))
            {
                foreach (var c in doc.RootElement.EnumerateArray())
                {
                    if (c.TryGetProperty("m", out var m)) Member(entity, p, c, m.GetString()!, changes);
                    else if (c.TryGetProperty("c", out var coll)) Link(entity, c, coll.GetString()!, changes);
                    else if (c.TryGetProperty("att", out var att) && permissions.CanReadAttachments(entity))
                        changes.Add(new HistoryChange
                        {
                            Attachment = c.TryGetProperty("name", out var name) ? name.GetString() ?? "" : "",
                            AttachmentAdded = att.ValueEquals("add"u8),
                        });
                    else if (c.TryGetProperty("a", out var a) && registry.FindAction(a.GetString()!) is { } descriptor
                             && permissions.CanExecute(descriptor))
                        action = descriptor.Id;
                }
            }
            var empty = changes.Count == 0 && action is null;
            if (empty && r.Op is AuditOp.Update or AuditOp.Link or AuditOp.Unlink or AuditOp.Action) continue;
            result.Add(new HistoryEntry(r, entity, action, changes));
        }
        return result;
    }

    private void Member(EntityDescriptor entity, EntityPermissions p, JsonElement c, string name, List<HistoryChange> changes)
    {
        var member = entity.FindMember(name) ?? entity.Members.FirstOrDefault(x => x.RenamedFrom.Contains(name, StringComparer.Ordinal));
        if (member is null || !p.CanReadMember(member.Index)) return;
        if (c.TryGetProperty("s", out _))
        {
            changes.Add(new HistoryChange { Member = member, Masked = true });
            return;
        }
        var hasOld = c.TryGetProperty("o", out var o);
        var hasNew = c.TryGetProperty("n", out var n);
        if (member.ReferenceEntityId is { } target && permissions.For(target).CanRead)
        {
            if (hasOld && o.ValueKind == JsonValueKind.String && o.TryGetGuid(out var og)) Add(target, og);
            if (hasNew && n.ValueKind == JsonValueKind.String && n.TryGetGuid(out var ng)) Add(target, ng);
        }
        changes.Add(new HistoryChange
        {
            Member = member, HasOld = hasOld, HasNew = hasNew,
            Old = hasOld ? Raw(member, o) : null, New = hasNew ? Raw(member, n) : null,
        });
    }

    /// <summary>JSON members are stored as text (canonical bytes); the API returns them as JSON again.</summary>
    private static string Raw(MemberDescriptor member, JsonElement value) =>
        member.DataType == DataType.Json && value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText();

    private void Link(EntityDescriptor entity, JsonElement c, string name, List<HistoryChange> changes)
    {
        if (entity.FindCollection(name) is not { } collection || !permissions.CanReadCollection(collection)) return;
        var ids = new List<Guid>();
        if (c.TryGetProperty("ids", out var array))
            foreach (var id in array.EnumerateArray())
                if (id.TryGetGuid(out var g)) ids.Add(g);
        foreach (var id in ids) Add(collection.ElementEntityId, id);
        changes.Add(new HistoryChange { Collection = collection, Ids = ids });
    }

    private void Add(string entityId, Guid id)
    {
        if (!References.TryGetValue(entityId, out var set)) References[entityId] = set = [];
        set.Add(id);
    }
}
