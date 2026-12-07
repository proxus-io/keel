using System.Globalization;
using Keel.Runtime.Live;
using Microsoft.Extensions.Configuration;

namespace Keel.AspNetCore.Live;

/// <summary>
/// Real-time invalidations over SSE (<c>GET /api/events</c>, <c>Keel:Live:*</c>):
/// <c>Enabled</c> (true), <c>Transport</c> (<c>postgres</c> | <c>local</c> | <c>off</c>; postgres = NOTIFY in the commit transaction,
/// multi-node; local = in-process, single node), <c>Channel</c> (<c>keel_live</c>), <c>HeartbeatSeconds</c> (25), <c>QueueCapacity</c> (256
/// events per connection; a slow reader gets one <c>reset</c> instead), <c>MaxConnectionsPerUser</c> (5, else 429),
/// <c>MaxConnections</c> (5000 per node, else 503), <c>MaxConnectionMinutes</c> (60; the stream also ends at the token's expiry with
/// <c>event: reauth</c>), <c>MaxIdsPerEvent</c> (100; larger changes are entity-wide).
/// Live telemetry (<c>PUT /api/live/subscriptions</c>): <c>TelemetryChannel</c> (default <c>{Channel}_telemetry</c>; relayed 1 Hz batches
/// between nodes), <c>TelemetryQueueCapacity</c> (64 frames per connection on top of <c>QueueCapacity</c>; a frame that does not fit
/// becomes a <c>gap</c>), <c>MaxTelemetrySubscriptions</c> (50 per connection), <c>TelemetryQueuedRows</c> (100 000 ingested rows waiting
/// for fan-out per node; beyond that rows are dropped and their subscribers get a <c>gap</c>).
/// </summary>
public sealed class KeelLiveOptions
{
    public bool Enabled { get; set; } = true;
    public LiveTransport Transport { get; set; } = LiveTransport.Postgres;
    public string Channel { get; set; } = "keel_live";
    public TimeSpan Heartbeat { get; set; } = TimeSpan.FromSeconds(25);
    public int QueueCapacity { get; set; } = 256;
    public int MaxConnectionsPerUser { get; set; } = 5;
    public int MaxConnections { get; set; } = 5000;
    public TimeSpan MaxConnectionDuration { get; set; } = TimeSpan.FromMinutes(60);
    public int MaxIdsPerEvent { get; set; } = 100;
    public string? TelemetryChannel { get; set; }
    public int TelemetryQueueCapacity { get; set; } = 64;
    public int MaxTelemetrySubscriptions { get; set; } = 50;
    public int TelemetryQueuedRows { get; set; } = 100_000;

    /// <summary>The NOTIFY channel of relayed live telemetry: <see cref="TelemetryChannel"/> or <c>{Channel}_telemetry</c>.</summary>
    public string EffectiveTelemetryChannel => TelemetryChannel ?? (Channel.Length <= 53 ? Channel : Channel[..53]) + "_telemetry";

    /// <summary>Is <c>GET /api/events</c> served (enabled and a transport configured)?</summary>
    public bool IsActive => Enabled && Transport != LiveTransport.Off;

    public KeelLiveOptions ReadFrom(IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(section);
        static int Int(string s) => int.Parse(s, CultureInfo.InvariantCulture);
        if (section["Enabled"] is { Length: > 0 } enabled) Enabled = bool.Parse(enabled);
        if (section["Transport"] is { Length: > 0 } transport)
            Transport = transport.ToLowerInvariant() switch
            {
                "postgres" => LiveTransport.Postgres,
                "local" => LiveTransport.Local,
                "off" => LiveTransport.Off,
                _ => throw new InvalidOperationException("Keel:Live:Transport must be 'postgres', 'local' or 'off'."),
            };
        if (section["Channel"] is { Length: > 0 } channel) Channel = channel;
        if (section["HeartbeatSeconds"] is { Length: > 0 } heartbeat) Heartbeat = TimeSpan.FromSeconds(Math.Clamp(Int(heartbeat), 1, 300));
        if (section["QueueCapacity"] is { Length: > 0 } capacity) QueueCapacity = Math.Clamp(Int(capacity), 1, 100_000);
        if (section["MaxConnectionsPerUser"] is { Length: > 0 } perUser) MaxConnectionsPerUser = Math.Max(1, Int(perUser));
        if (section["MaxConnections"] is { Length: > 0 } max) MaxConnections = Math.Max(1, Int(max));
        if (section["MaxConnectionMinutes"] is { Length: > 0 } minutes)
            MaxConnectionDuration = TimeSpan.FromMinutes(Math.Clamp(Int(minutes), 1, 24 * 60));
        if (section["MaxIdsPerEvent"] is { Length: > 0 } ids) MaxIdsPerEvent = Math.Clamp(Int(ids), 1, 1000);
        if (section["TelemetryChannel"] is { Length: > 0 } telemetryChannel) TelemetryChannel = telemetryChannel;
        if (section["TelemetryQueueCapacity"] is { Length: > 0 } frames) TelemetryQueueCapacity = Math.Clamp(Int(frames), 1, 10_000);
        if (section["MaxTelemetrySubscriptions"] is { Length: > 0 } subs) MaxTelemetrySubscriptions = Math.Clamp(Int(subs), 0, 1000);
        if (section["TelemetryQueuedRows"] is { Length: > 0 } rows) TelemetryQueuedRows = Math.Clamp(Int(rows), 1, 10_000_000);
        Validate();
        return this;
    }

    /// <summary>The channel must be a plain lower-case identifier (it is used in <c>LISTEN</c>, which takes no parameters).</summary>
    public void Validate()
    {
        if (!IsIdentifier(Channel))
            throw new InvalidOperationException("Keel:Live:Channel must be a lower-case identifier ([a-z_][a-z0-9_]*, at most 63 characters).");
        if (!IsIdentifier(EffectiveTelemetryChannel) || EffectiveTelemetryChannel == Channel)
            throw new InvalidOperationException("Keel:Live:TelemetryChannel must be a lower-case identifier ([a-z_][a-z0-9_]*, at most 63 characters) other than Keel:Live:Channel.");
    }

    private static bool IsIdentifier(string? name) =>
        name is { Length: > 0 and <= 63 } && (char.IsAsciiLetterLower(name[0]) || name[0] == '_')
        && name.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_');
}
