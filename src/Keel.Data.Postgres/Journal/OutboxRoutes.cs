using System.Collections.Frozen;
using Keel.Events;

namespace Keel.Data.Postgres;

/// <summary>Consumers per outbox topic (<c>entity.changed</c>, <c>entity.changed/{EntityId}</c>, <c>audit</c>): computed once from the registered
/// <see cref="IKeelEventHandler"/>s. Fan-out happens at write time and only to subscribers: no consumers, no rows.</summary>
public sealed class OutboxRoutes
{
    public static readonly OutboxRoutes Empty = new(FrozenDictionary<string, string[]>.Empty);

    public OutboxRoutes(FrozenDictionary<string, string[]> consumersByTopic) => ConsumersByTopic = consumersByTopic;

    public FrozenDictionary<string, string[]> ConsumersByTopic { get; }

    public bool IsEmpty => ConsumersByTopic.Count == 0;

    /// <summary>Routes of <paramref name="handlers"/>; duplicate or invalid names fail (startup).</summary>
    public static OutboxRoutes From(IEnumerable<IKeelEventHandler> handlers)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var byTopic = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var h in handlers)
        {
            if (h.Name is not { Length: > 0 and <= 200 } name || name.Any(char.IsControl))
                throw new InvalidOperationException("Keel event handler names must be 1..200 printable characters.");
            if (!names.Add(name)) throw new InvalidOperationException($"Duplicate Keel event handler name '{name}'.");
            foreach (var topic in h.Topics.Distinct(StringComparer.Ordinal))
            {
                if (!byTopic.TryGetValue(topic, out var list)) byTopic[topic] = list = [];
                list.Add(name);
            }
        }
        return new OutboxRoutes(byTopic.ToFrozenDictionary(kv => kv.Key, kv => kv.Value.ToArray(), StringComparer.Ordinal));
    }

    /// <summary>Consumers of an <c>entity.changed</c> event of <paramref name="entityId"/> (generic and entity-specific subscribers).</summary>
    public IEnumerable<string> EntityChanged(string entityId) =>
        Of(KeelTopics.EntityChanged).Concat(Of(KeelTopics.EntityChangedOf(entityId))).Distinct(StringComparer.Ordinal);

    public IReadOnlyList<string> Of(string topic) => ConsumersByTopic.TryGetValue(topic, out var c) ? c : [];
}

/// <summary>Wakes the local outbox dispatcher after a commit wrote outbox rows (other nodes poll).</summary>
public sealed class OutboxSignal
{
    private readonly SemaphoreSlim _signal = new(0, 1);

    public void Pulse()
    {
        try
        {
            if (_signal.CurrentCount == 0) _signal.Release();
        }
        catch (SemaphoreFullException)
        {
            // already signalled
        }
    }

    /// <summary>Waits for a pulse or <paramref name="timeout"/>; true when pulsed.</summary>
    public Task<bool> WaitAsync(TimeSpan timeout, CancellationToken cancellationToken) => _signal.WaitAsync(timeout, cancellationToken);
}

/// <summary>An audit entry recorded during the unit of work (links, actions) and written with the commit. A raw entry (<see cref="Entity"/>
/// null, <see cref="RawEntityId"/> set, e.g. <c>Keel.Security</c>) is written whatever the audit policy says: it records a privileged
/// administrative act, not a model object.</summary>
public sealed record PendingAudit(Metadata.EntityDescriptor? Entity, Guid ObjectId, Runtime.Audit.AuditOp Op, string Changes)
{
    public string? RawEntityId { get; init; }
}
