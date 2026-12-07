namespace Keel.AspNetCore.Live;

/// <summary>Live telemetry on the event stream: the node's <see cref="TelemetryLiveBus"/> and the lookup of a stream by its connection id.</summary>
public sealed partial class LiveHub
{
    /// <summary>Interest-based live telemetry of this node's streams (<c>PUT /api/live/subscriptions</c>).</summary>
    public TelemetryLiveBus Telemetry { get; }

    /// <summary>The open stream with <paramref name="connectionId"/> on this node, or null.</summary>
    public LiveSubscription? FindConnection(string connectionId)
    {
        ArgumentNullException.ThrowIfNull(connectionId);
        lock (_lock) return _byConnection.GetValueOrDefault(connectionId);
    }
}
