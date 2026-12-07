using Keel.Logic;

namespace Keel.Events;

/// <summary>
/// A consumer of the transactional outbox. Events are written in the commit transaction of the change that caused them and
/// delivered at least once by the outbox dispatcher (one outbox row per event and consumer, so consumers retry independently):
/// handlers must be idempotent on <see cref="KeelEvent.Id"/>. Register explicitly (no assembly scanning):
/// <c>services.AddKeelEventHandler(sp =&gt; new LowStockHandler(...))</c>. Handlers must not take the Keel runtime in their constructor;
/// they use <see cref="KeelEventContext"/>.
/// </summary>
public interface IKeelEventHandler
{
    /// <summary>Stable, unique consumer id stored in outbox rows (e.g. <c>Sample.LowStock</c>); renaming it orphans pending rows.</summary>
    string Name { get; }

    /// <summary>Subscribed topics: <c>entity.changed</c>, <c>entity.changed/{EntityId}</c>, <c>audit</c>.</summary>
    IReadOnlyCollection<string> Topics { get; }

    ValueTask HandleAsync(KeelEvent e, KeelEventContext context, CancellationToken cancellationToken);
}

/// <summary>What a handler can use while handling one event.</summary>
public abstract class KeelEventContext
{
    /// <summary>The tenant of the event.</summary>
    public abstract Guid TenantId { get; }
    public abstract IServiceProvider Services { get; }

    /// <summary>A system session in the event's tenant (no role permissions; the reason is logged, event 20).</summary>
    public abstract IKeelSession CreateSystemSession(string reason);
}
