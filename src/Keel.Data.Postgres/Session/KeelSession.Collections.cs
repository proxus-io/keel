using Keel.Criteria;
using Keel.Data;
using Keel.Metadata;
using Keel.Runtime;
using Keel.Runtime.Data;
using Keel.Runtime.Query;
using Keel.Runtime.Sql;
using Keel.Security;

namespace Keel.Data.Postgres;

/// <summary>Collections (load, many-to-many links) and delete behaviors (cascade / set null / restrict) of a session.</summary>
public sealed partial class KeelSession
{
    // ----------------------------------------------------------------- collections

    public async ValueTask<IReadOnlyList<TElement>> LoadCollectionAsync<TOwner, TElement>(TOwner owner,
        CollectionHandle<TOwner, TElement> collection, CriteriaNode? filter = null, CancellationToken cancellationToken = default)
        where TOwner : class, IKeelEntity<TOwner> where TElement : class, IKeelEntity<TElement>
    {
        ArgumentNullException.ThrowIfNull(collection);
        var entries = await LoadCollectionAsync(Entry(owner), collection.Name, filter, cancellationToken);
        return [.. entries.Select(e => (TElement)e.Object)];
    }

    /// <summary>
    /// The readable elements of <paramref name="name"/> of the tracked <paramref name="owner"/> as this unit of work sees them. Stored
    /// elements (the caller's read predicate, <paramref name="filter"/> as trusted criteria) are merged with tracked changes: deleted
    /// elements and elements moved to another owner are excluded; tracked elements moved to this owner (including new ones) are
    /// included when <paramref name="filter"/> is null (a filter applies to stored elements only).
    /// </summary>
    public async ValueTask<IReadOnlyList<SessionEntry>> LoadCollectionAsync(SessionEntry owner, string name, CriteriaNode? filter,
        CancellationToken cancellationToken)
    {
        EnsureOpen();
        var collection = owner.Entity.FindCollection(name)
            ?? throw new ArgumentException($"'{owner.Entity.Id}' has no collection '{name}'.", nameof(name));
        var element = Registry.Get(collection.ElementEntityId);
        var result = new List<SessionEntry>();
        if (owner.State != SessionObjectState.New)
        {
            Guid? after = null;
            while (true)
            {
                var page = await LoadManyAsync(element, new SessionLoad
                {
                    Scope = new CollectionScope(collection, owner.Key), Filter = filter, Take = SqlCompilerOptions.MaxTake, AfterKey = after,
                }, cancellationToken);
                result.AddRange(page);
                if (page.Count < SqlCompilerOptions.MaxTake) break;
                after = page[^1].Key;
            }
        }
        if (collection.InverseMember is not { } inverseName) return [.. result.Where(e => e.State != SessionObjectState.Deleted)];

        var inverse = element.FindMember(inverseName)!;
        bool PointsHere(SessionEntry e) => e.Current()[inverse.Index] is { IsNull: false } v && v.AsGuid == owner.Key;
        result.RemoveAll(e => e.State == SessionObjectState.Deleted || !PointsHere(e));
        if (filter is null)
        {
            foreach (var e in _entries)
                if (ReferenceEquals(e.Entity, element) && e.State != SessionObjectState.Deleted && !result.Contains(e) && PointsHere(e))
                    result.Add(e);
        }
        return result;
    }

    public async ValueTask<int> LinkAsync<TOwner, TTarget>(TOwner owner, CollectionHandle<TOwner, TTarget> collection,
        IEnumerable<Guid> targetIds, CancellationToken cancellationToken = default)
        where TOwner : class, IKeelEntity<TOwner> where TTarget : class, IKeelEntity<TTarget>
    {
        ArgumentNullException.ThrowIfNull(collection);
        return await LinkAsync(Entry(owner), collection.Name, targetIds, link: true, cancellationToken);
    }

    public async ValueTask<int> UnlinkAsync<TOwner, TTarget>(TOwner owner, CollectionHandle<TOwner, TTarget> collection,
        IEnumerable<Guid> targetIds, CancellationToken cancellationToken = default)
        where TOwner : class, IKeelEntity<TOwner> where TTarget : class, IKeelEntity<TTarget>
    {
        ArgumentNullException.ThrowIfNull(collection);
        return await LinkAsync(Entry(owner), collection.Name, targetIds, link: false, cancellationToken);
    }

    /// <summary>
    /// Adds or removes many-to-many links immediately (in the session's transaction). The owner must be a stored object the caller may
    /// write (403); every target must exist in the tenant and be readable by the caller, else the same 400 as a missing reference —
    /// missing, foreign-tenant and unreadable targets are indistinguishable. Returns the number of links added / removed.
    /// </summary>
    public async ValueTask<int> LinkAsync(SessionEntry owner, string name, IEnumerable<Guid> targetIds, bool link, CancellationToken cancellationToken)
    {
        EnsureOpen();
        EnsureWritable();
        ArgumentNullException.ThrowIfNull(targetIds);
        var collection = owner.Entity.FindCollection(name)
            ?? throw new ArgumentException($"'{owner.Entity.Id}' has no collection '{name}'.", nameof(name));
        if (!collection.IsManyToMany) throw new KeelQueryException($"'{collection.Caption}' is not a many-to-many collection.");
        if (owner.State != SessionObjectState.Loaded)
            throw new InvalidOperationException("Links can be changed on stored, not deleted objects only (commit a new owner first).");
        if (!Permissions.For(owner.Entity).CanWrite || !owner.CanWrite)
            throw new KeelForbiddenException($"This '{owner.Entity.Caption}' object cannot be changed with your permissions.");
        var ids = targetIds.Distinct().ToList();
        if (ids.Count == 0) return 0;
        if (ids.Count > SqlCompilerOptions.MaxTake) throw new KeelQueryException($"At most {SqlCompilerOptions.MaxTake} ids can be linked at once.");
        if (ids.Contains(Guid.Empty)) throw KeelQueryException.MissingReference();

        var element = Registry.Get(collection.ElementEntityId);
        var readable = await ReadAsync(Compiler.BuildReadableKeys(element, ids, Permissions.For(element), Context), cancellationToken);
        if (readable.Count != ids.Count) throw KeelQueryException.MissingReference();
        var spec = link ? Compiler.BuildLink(collection, owner.Key, ids, Context) : Compiler.BuildUnlink(collection, owner.Key, ids, Context);
        var changed = await ReadAsync(spec, cancellationToken);
        if (changed.Count > 0) _pendingLive.Add(new LiveLink(owner.Entity.Id, owner.Key, collection.Name));
        if (changed.Count > 0 && Executor.Journal.IsAudited(owner.Entity))
            _pendingAudit.Add(new PendingAudit(owner.Entity, owner.Key, link ? Runtime.Audit.AuditOp.Link : Runtime.Audit.AuditOp.Unlink,
                Runtime.Audit.AuditDiff.Links(collection.Name, [.. changed.Select(r => r[0].AsGuid)])));
        return changed.Count;
    }

    // ----------------------------------------------------------------- delete behaviors

    /// <summary>
    /// Applies <see cref="DeleteBehavior.Cascade"/> and <see cref="DeleteBehavior.SetNull"/> of the references to a deleted object
    /// (called in the logic rounds, so dependents' logic runs in the next round). Dependents are found tenant-wide as trusted code and
    /// locked; each must then be readable and deletable (cascade) or writable including the reference member (set null) by the caller,
    /// else 403 — the whole commit rolls back. Changes are the caller's (not trusted): permissions and reference checks apply.
    /// </summary>
    private async ValueTask CascadeAsync(SessionEntry deleted, CancellationToken cancellationToken)
    {
        if (deleted.Discarded) return;
        foreach (var (entity, member) in Registry.ReferencesTo(deleted.Entity.Id))
        {
            if (member.OnDelete == DeleteBehavior.Restrict || entity.Kind != EntityKind.Entity || entity.Key is null) continue;
            foreach (var e in _entries) // dependents the caller already deleted must still go before this object
                if (ReferenceEquals(e.Entity, entity) && e.State == SessionObjectState.Deleted && !e.Discarded
                    && e.Current()[member.Index] is { IsNull: false } v && v.AsGuid == deleted.Key)
                    e.DeleteOrder = ++_deleteOrder;
            var dependents = await DependentsAsync(entity, member, deleted.Key, cancellationToken);
            if (dependents.Count == 0) continue;
            var permissions = Permissions.For(entity);
            string Related() => permissions.CanRead ? $"related '{entity.Caption}' objects" : "related objects";
            var cascade = member.OnDelete == DeleteBehavior.Cascade;
            if (cascade ? !permissions.CanDelete : !permissions.CanWrite || !permissions.CanWriteMember(member.Index))
                throw new KeelForbiddenException($"This '{deleted.Entity.Caption}' object cannot be deleted: {Related()} cannot be {(cascade ? "deleted" : "changed")} with your permissions.");
            var wasInLogic = _inLogic;
            _inLogic = false; // dependents are changed on the caller's behalf, not by trusted logic
            try
            {
                foreach (var key in dependents)
                {
                    var entry = await LoadAsync(entity, key, cascade ? Operations.Delete : Operations.Write, forUpdate: true, [], cancellationToken);
                    if (entry is null || (cascade ? !entry.CanDelete : !entry.CanWrite))
                        throw new KeelForbiddenException($"This '{deleted.Entity.Caption}' object cannot be deleted: {Related()} cannot be {(cascade ? "deleted" : "changed")} with your permissions.");
                    if (entry.State == SessionObjectState.Deleted) { entry.DeleteOrder = ++_deleteOrder; continue; }
                    if (cascade)
                    {
                        Delete(entry);
                        continue;
                    }
                    var values = new object?[entity.Members.Count];
                    var present = new bool[entity.Members.Count];
                    present[member.Index] = true;
                    Apply(entry, values, present);
                }
            }
            finally
            {
                _inLogic = wasInLogic;
            }
        }
    }

    /// <summary>
    /// <see cref="DeleteBehavior.Restrict"/> (after the logic rounds): a deleted object may not be referenced by any object that stays.
    /// 400 with a message naming the referencing type only when the caller can read that type — never an object, a value or a count.
    /// </summary>
    private async ValueTask CheckRestrictAsync(CancellationToken cancellationToken)
    {
        foreach (var deleted in _entries.Where(e => e.State == SessionObjectState.Deleted && !e.Discarded).ToList())
        {
            foreach (var (entity, member) in Registry.ReferencesTo(deleted.Entity.Id))
            {
                if (member.OnDelete != DeleteBehavior.Restrict || entity.Kind != EntityKind.Entity || entity.Key is null) continue;
                if ((await DependentsAsync(entity, member, deleted.Key, cancellationToken)).Count == 0) continue;
                var what = Permissions.For(entity).CanRead ? $"'{entity.Caption}' objects" : "other objects";
                throw new KeelValidationException(deleted.ErrorPath ?? "",
                    $"This '{deleted.Entity.Caption}' object cannot be deleted: it is still referenced by {what}.");
            }
        }
    }

    /// <summary>
    /// Keys of the objects that reference <paramref name="key"/> through <paramref name="member"/> once this unit of work is written:
    /// stored rows (trusted, tenant-wide, locked) minus tracked objects deleted or pointing elsewhere, plus tracked objects pointing here.
    /// </summary>
    private async ValueTask<List<Guid>> DependentsAsync(EntityDescriptor entity, MemberDescriptor member, Guid key, CancellationToken cancellationToken)
    {
        var rows = await ReadAsync(Compiler.BuildDependents(entity, member, key, Context), cancellationToken);
        var keys = rows.Select(r => r[0].AsGuid).ToList();
        foreach (var e in _entries)
        {
            if (!ReferenceEquals(e.Entity, entity)) continue;
            var points = e.Current()[member.Index] is { IsNull: false } v && v.AsGuid == key;
            var stays = e.State != SessionObjectState.Deleted && !e.Discarded;
            keys.Remove(e.Key);
            if (stays && points) keys.Add(e.Key);
        }
        return keys;
    }
}
