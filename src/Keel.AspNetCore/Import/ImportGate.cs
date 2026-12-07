namespace Keel.AspNetCore.Import;

/// <summary>
/// Per-node concurrency of import runs (preview and commit): at most one running import per (tenant, user) and at most
/// <see cref="KeelImportOptions.MaxConcurrent"/> in total. A refused run is 429 <c>import.concurrent</c> with <c>Retry-After</c>.
/// Registered as a singleton by <c>AddKeel</c>.
/// </summary>
public sealed class ImportGate
{
    private readonly Lock _lock = new();
    private readonly HashSet<(Guid Tenant, Guid User)> _users = [];

    /// <summary>Running imports on this node.</summary>
    public int Running { get; private set; }

    /// <summary>A lease to dispose when the run ends, or null when the caller or the node is at its limit.</summary>
    public IDisposable? TryEnter(Guid tenant, Guid user, int maxConcurrent)
    {
        lock (_lock)
        {
            if (Running >= maxConcurrent || !_users.Add((tenant, user))) return null;
            Running++;
            return new Lease(this, (tenant, user));
        }
    }

    private void Exit((Guid, Guid) key)
    {
        lock (_lock)
        {
            if (_users.Remove(key)) Running--;
        }
    }

    private sealed class Lease(ImportGate gate, (Guid, Guid) key) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) gate.Exit(key);
        }
    }
}
