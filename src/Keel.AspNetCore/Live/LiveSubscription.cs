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
/// Live telemetry frames share the queue but are counted separately (at most <c>TelemetryQueueCapacity</c> queued, on top of
/// <c>QueueCapacity</c>): a frame that does not fit is dropped and its subscription sends a <c>gap</c> instead, so telemetry never pushes
/// change events into a reset. Dispose removes it from the hub (and its telemetry subscriptions).
/// </summary>
public sealed class LiveSubscription : IDisposable
{
    public const string TelemetryEvent = "telemetry", GapEvent = "gap";

    private readonly Channel<LiveMessage> _channel;
    private readonly LiveHub _hub;
    private int _overflowed;
    private int _disposed;
    private int _telemetryQueued;
    private int _eventsQueued;
    private readonly int _capacity;
    private readonly int _telemetryCapacity;

    internal LiveSubscription(LiveHub hub, CurrentUser user, EffectivePermissions permissions, int capacity, Guid? viewAsAdmin = null,
        int telemetryCapacity = 0)
    {
        _hub = hub;
        _capacity = capacity;
        _telemetryCapacity = telemetryCapacity;
        ConnectionId = Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        User = user;
        Permissions = permissions;
        IsViewAs = viewAsAdmin is not null;
        LimitUserId = viewAsAdmin ?? user.UserId;
        _channel = Channel.CreateBounded<LiveMessage>(new BoundedChannelOptions(capacity + telemetryCapacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false,
        });
    }

    /// <summary>Unguessable id of the stream (sent in <c>hello</c>): <c>PUT /api/live/subscriptions</c> names it, and only the stream's own
    /// user may change its telemetry subscriptions.</summary>
    public string ConnectionId { get; }
    public CurrentUser User { get; }
    public Guid TenantId => User.TenantId;
    public Guid UserId => User.UserId;
    public EffectivePermissions Permissions { get; }
    /// <summary>An administrator's view-as stream: <see cref="User"/> is the viewed user, events never carry <c>self: true</c>.</summary>
    public bool IsViewAs { get; }
    /// <summary>The user the per-user connection limit counts against (the administrator under view-as).</summary>
    internal Guid LimitUserId { get; }
    public ChannelReader<LiveMessage> Reader => _channel.Reader;

    /// <summary>The telemetry subscriptions of this stream (replaced as a whole by <see cref="TelemetryLiveBus.Replace"/>).</summary>
    public TelemetryInterest[] Telemetry { get; internal set; } = [];

    /// <summary>Reads the next queued message (telemetry frames free their telemetry slot).</summary>
    public bool TryRead(out LiveMessage message)
    {
        if (!_channel.Reader.TryRead(out message)) return false;
        Interlocked.Decrement(ref IsTelemetry(message) ? ref _telemetryQueued : ref _eventsQueued);
        return true;
    }

    private static bool IsTelemetry(LiveMessage message) =>
        ReferenceEquals(message.Event, TelemetryEvent) || ReferenceEquals(message.Event, GapEvent);

    /// <summary>Queues a telemetry frame or gap; false when the telemetry share of the queue is full (the caller marks a gap).</summary>
    internal bool TryEnqueueTelemetry(LiveMessage message)
    {
        if (Volatile.Read(ref _disposed) == 1 || Volatile.Read(ref _overflowed) == 1) return false;
        if (Interlocked.Increment(ref _telemetryQueued) > _telemetryCapacity || !_channel.Writer.TryWrite(message))
        {
            Interlocked.Decrement(ref _telemetryQueued);
            KeelInstrumentation.LiveDropped.Add(1);
            return false;
        }
        return true;
    }

    /// <summary>Queues a message; false (and the subscription overflowed) when the queue is full.</summary>
    internal bool TryEnqueue(LiveMessage message)
    {
        if (Volatile.Read(ref _overflowed) == 1) { KeelInstrumentation.LiveDropped.Add(1); return false; }
        if (Interlocked.Increment(ref _eventsQueued) <= _capacity && _channel.Writer.TryWrite(message)) return true;
        Interlocked.Decrement(ref _eventsQueued);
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
        while (TryRead(out _)) { }
        return true;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        _channel.Writer.TryComplete();
        _hub.Remove(this);
    }
}
