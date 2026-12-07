namespace Keel.Tooling.Dev;

/// <summary>
/// Signals rebuilds of the host assembly (written by <c>dotnet watch</c>): a <see cref="FileSystemWatcher"/> on the file, debounced
/// (a build writes it several times).
/// </summary>
public sealed class DevRebuildWatcher : IDisposable
{
    private readonly FileSystemWatcher _watcher;
    private readonly Timer _debounce;
    private readonly TimeSpan _delay;

    private DevRebuildWatcher(string assembly, Action onRebuild, TimeSpan delay)
    {
        _delay = delay;
        _debounce = new Timer(_ => onRebuild(), null, Timeout.Infinite, Timeout.Infinite);
        _watcher = new FileSystemWatcher(Path.GetDirectoryName(assembly)!, Path.GetFileName(assembly))
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName | NotifyFilters.CreationTime,
        };
        _watcher.Changed += (_, _) => Touch();
        _watcher.Created += (_, _) => Touch();
        _watcher.Renamed += (_, _) => Touch();
        _watcher.EnableRaisingEvents = true;
    }

    /// <summary>Watches <paramref name="assembly"/>; <paramref name="onRebuild"/> runs 1.5 s after the last write.</summary>
    public static IDisposable Watch(string assembly, Action onRebuild) => new DevRebuildWatcher(assembly, onRebuild, TimeSpan.FromSeconds(1.5));

    private void Touch() => _debounce.Change(_delay, Timeout.InfiniteTimeSpan);

    public void Dispose()
    {
        _watcher.Dispose();
        _debounce.Dispose();
    }
}
