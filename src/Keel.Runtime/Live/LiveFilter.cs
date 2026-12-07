using Keel.Criteria;
using Keel.Metadata;
using Keel.Runtime.Security;

namespace Keel.Runtime.Live;

/// <summary>What one subscriber is told about one <see cref="LiveGroup"/>: never values, member names or the actor.</summary>
/// <param name="Op"><c>create</c>, <c>update</c> or <c>delete</c> (link changes are updates of the owner).</param>
/// <param name="Ids">Null = entity-wide (refetch everything of the entity).</param>
/// <param name="Versions">Row versions parallel to <paramref name="Ids"/> (null for deletes and entity-wide events).</param>
/// <param name="Self">The subscriber made the change itself (lets the client skip refetching its own save).</param>
public sealed record LiveClientEvent(string EntityId, string Op, IReadOnlyList<Guid>? Ids, IReadOnlyList<long>? Versions, bool Self);

/// <summary>
/// Per-subscriber filtering of committed changes (pure). A change is delivered only when the subscriber could observe it through
/// the secured API:
/// <list type="number">
/// <item>unknown entity, or the entity is not readable ⇒ nothing;</item>
/// <item>an update whose changed members are all unreadable ⇒ nothing (otherwise "Cost changed" is a timing oracle; calculated members
/// are readable only when all their stored dependencies are, so they need no extra rule);</item>
/// <item>a link change ⇒ the owner and the collection's element entity must be readable; delivered as an update of the owner;</item>
/// <item>ids and versions only when the subscriber's read predicate is unconditionally TRUE; criteria-scoped readers get an
/// entity-wide event (<c>ids: null</c>), so they learn neither ids outside their scope nor activity on them;</item>
/// <item><c>self</c> only says that the subscriber made the change; the actor's id is never forwarded.</item>
/// </list>
/// </summary>
public static class LiveFilter
{
    public static LiveClientEvent? For(LiveGroup group, EffectivePermissions permissions, bool self, ModelRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(permissions);
        ArgumentNullException.ThrowIfNull(registry);
        if (registry.Find(group.EntityId) is not { } entity) return null;
        var p = permissions.For(entity);
        if (!p.CanRead) return null;
        switch (group.Op)
        {
            case LiveOp.Update when group.Members.Count > 0 && !group.Members.Any(p.CanReadMember):
                return null;
            case LiveOp.Link:
                if (group.Collection is not { } name || entity.FindCollection(name) is not { } collection
                    || registry.Find(collection.ElementEntityId) is null || !permissions.CanReadCollection(collection))
                    return null;
                break;
        }
        var op = group.Op switch
        {
            LiveOp.Create => "create",
            LiveOp.Delete => "delete",
            _ => "update",
        };
        var unrestricted = p.ReadPredicate is ConstantNode { Value: true };
        var ids = unrestricted ? group.Ids : null;
        var versions = ids is not null && group.Op is LiveOp.Create or LiveOp.Update ? group.Versions : null;
        return new LiveClientEvent(entity.Id, op, ids, versions, self);
    }
}
