using System.Threading.Channels;
using Keel.Runtime.Diagnostics;
using Keel.Runtime.Security;
using Keel.Security;

namespace Keel.AspNetCore.Live;

/// <summary>One SSE message for a subscriber: the event type and its JSON data (already filtered for that subscriber).</summary>
public readonly record struct LiveMessage(string Event, string Data);

/// <summary>Why <see cref="LiveHub.TryAdd"/> refused a connection.</summary>
public enum LiveRejection : byte
{
    None,
    /// <summary><c>Keel:Live:MaxConnectionsPerUser</c> reached (429).</summary>
    UserLimit,
    /// <summary><c>Keel:Live:MaxConnections</c> reached on this node (503).</summary>
    NodeLimit,
}

/// <summary>
/// One open event stream: a bounded queue the hub writes with <c>TryWrite</c> (never blocking a commit). When the queue is full the
/// subscription is marked overflowed and further events are dropped; the stream then drains the queue and sends a single
/// <c>reset</c> (the client refetches everything), so a stalled reader costs at most <c>QueueCapacity</c> messages of memory.
/// Dispose removes it from the hub.
/// </summary>
public sealed class LiveSubscription : IDisposable
{
    private readonly Channel<LiveMessage> _channel;
    private readonly LiveHub _hub;
    private int _overflowed;
    private int _disposed;

    internal LiveSubscription(LiveHub hub, CurrentUser user, EffectivePermissions permissions, int capacity, Guid? viewAsAdmin = null)
    {
        _hub = hub;
        User = user;
        Permissions = permissions;
        IsViewAs = viewAsAdmin is not null;
        LimitUserId = viewAsAdmin ?? user.UserId;
        _channel = Channel.CreateBounded<LiveMessage>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false,
        });
    }

    public CurrentUser User { get; }
    public Guid TenantId => User.TenantId;
    public Guid UserId => User.UserId;
    public EffectivePermissions Permissions { get; }
    /// <summary>An administrator's view-as stream: <see cref="User"/> is the viewed user, events never carry <c>self: true</c>.</summary>
    public bool IsViewAs { get; }
    /// <summary>The user the per-user connection limit counts against (the administrator under view-as).</summary>
    internal Guid LimitUserId { get; }
    public ChannelReader<LiveMessage> Reader => _channel.Reader;

    /// <summary>Queues a message; false (and the subscription overflowed) when the queue is full.</summary>
    internal bool TryEnqueue(LiveMessage message)
    {
        if (Volatile.Read(ref _overflowed) == 1) { KeelInstrumentation.LiveDropped.Add(1); return false; }
        if (_channel.Writer.TryWrite(message)) return true;
        if (Volatile.Read(ref _disposed) == 0)
        {
            Interlocked.Exchange(ref _overflowed, 1);
            KeelInstrumentation.LiveDropped.Add(1);
        }
        return false;
    }

    /// <summary>True once after the queue overflowed: the queued messages are discarded and the caller must send a reset.</summary>
    public bool TakeOverflow()
    {
        if (Interlocked.Exchange(ref _overflowed, 0) == 0) return false;
        while (_channel.Reader.TryRead(out _)) { }
        return true;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        _channel.Writer.TryComplete();
        _hub.Remove(this);
    }
}
