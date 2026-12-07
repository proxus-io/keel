namespace Keel.Runtime.Caching;

/// <summary>
/// A thread-safe cache of at most <see cref="Capacity"/> entries that evicts the least recently used entry when full (instead of
/// dropping everything, so a client cycling through many keys cannot evict every other caller's entry at once). The factory runs outside
/// the lock; concurrent misses of one key may build it twice, the first stored value wins.
/// </summary>
public sealed class LruCache<TKey, TValue>(int capacity) where TKey : notnull
{
    private readonly Dictionary<TKey, LinkedListNode<(TKey Key, TValue Value)>> _map = new();
    private readonly LinkedList<(TKey Key, TValue Value)> _order = new();
    private readonly Lock _lock = new();

    public int Capacity { get; } = capacity > 0 ? capacity : throw new ArgumentOutOfRangeException(nameof(capacity));

    public int Count
    {
        get { lock (_lock) return _map.Count; }
    }

    public bool TryGetValue(TKey key, out TValue value)
    {
        lock (_lock)
        {
            if (_map.TryGetValue(key, out var node))
            {
                _order.Remove(node);
                _order.AddFirst(node);
                value = node.Value.Value;
                return true;
            }
        }
        value = default!;
        return false;
    }

    public TValue GetOrAdd<TArg>(TKey key, Func<TKey, TArg, TValue> factory, TArg arg)
    {
        ArgumentNullException.ThrowIfNull(factory);
        if (TryGetValue(key, out var cached)) return cached;
        var value = factory(key, arg);
        lock (_lock)
        {
            if (_map.TryGetValue(key, out var existing)) return existing.Value.Value;
            if (_map.Count >= Capacity && _order.Last is { } oldest)
            {
                _order.RemoveLast();
                _map.Remove(oldest.Value.Key);
            }
            _map[key] = _order.AddFirst((key, value));
        }
        return value;
    }
}
