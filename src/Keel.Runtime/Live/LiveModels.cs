namespace Keel.Runtime.Live;

/// <summary>The kind of change of a <see cref="LiveGroup"/>.</summary>
public enum LiveOp : byte
{
    Create,
    Update,
    Delete,
    /// <summary>Many-to-many links of an owner changed (<see cref="LiveGroup.Collection"/>); clients see an update of the owner.</summary>
    Link,
}

/// <summary>
/// The objects of one entity changed the same way by one commit. Never carries values: ids, row versions (create / update) and, for
/// updates, the indexes of the changed members (used only to decide who may hear about the change, never forwarded to clients).
/// </summary>
/// <param name="Ids">Changed object ids; null = entity-wide (more than <c>Keel:Live:MaxIdsPerEvent</c> objects).</param>
/// <param name="Versions">Row versions parallel to <paramref name="Ids"/> after the commit (null for deletes and entity-wide groups).</param>
/// <param name="Members">Changed member indexes of an update (empty for create / delete / link, or when unknown).</param>
/// <param name="Collection">The many-to-many collection of a <see cref="LiveOp.Link"/> group.</param>
public sealed record LiveGroup(string EntityId, LiveOp Op, IReadOnlyList<Guid>? Ids, IReadOnlyList<long>? Versions,
    IReadOnlyList<int> Members, string? Collection = null);

/// <summary>The changes of one committed unit of work in one tenant. <paramref name="ActorId"/> is never forwarded to clients.</summary>
public sealed record LiveBatch(Guid TenantId, Guid ActorId, IReadOnlyList<LiveGroup> Groups);

/// <summary>Receives committed changes (the SSE hub). Implementations never block the caller.</summary>
public interface ILiveSink
{
    void Publish(LiveBatch batch);

    /// <summary>Events may have been lost (listener reconnect): every subscriber must refetch.</summary>
    void ResetAll(string reason);
}

/// <summary>How committed changes reach the SSE hub (<c>Keel:Live:Transport</c>).</summary>
public enum LiveTransport : byte
{
    /// <summary>No events are produced.</summary>
    Off,
    /// <summary>In-process only, published after COMMIT (single node, tests).</summary>
    Local,
    /// <summary>PostgreSQL <c>NOTIFY</c> inside the commit transaction (delivered on COMMIT to every node that LISTENs).</summary>
    Postgres,
}
