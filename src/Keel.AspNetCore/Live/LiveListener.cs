using Keel.Runtime.Live;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Keel.AspNetCore.Live;

/// <summary>
/// Delivers the change notifications of every node's commits to this node's <see cref="LiveHub"/> (<c>Keel:Live:Transport=postgres</c>).
/// One dedicated, unpooled connection as the application role runs <c>LISTEN {channel}</c> (it touches no table, so RLS does not
/// matter); NOTIFY is per database, so hosts on other databases never hear these events. The committing node hears its own
/// NOTIFY too: there is a single delivery path. The same connection listens on <c>TelemetryChannel</c> for relayed live telemetry
/// (<see cref="TelemetryLiveService"/>; a node ignores its own relay notifications). Every 30 s without notifications a <c>SELECT 1</c> keeps the connection alive.
/// On any failure every subscriber gets a <c>reset</c> (events may have been lost) and the listener reconnects with backoff
/// 1 → 30 s ± 20 %. Malformed payloads are dropped (event 73). Log events: 70 connected, 71 lost (Warning).
/// </summary>
public sealed partial class LiveListener(KeelRuntime runtime, ILogger<LiveListener> logger) : BackgroundService
{
    private static readonly TimeSpan Keepalive = TimeSpan.FromSeconds(30);

    /// <summary>Set once the first LISTEN succeeded (tests wait for it).</summary>
    public Task Listening => _listening.Task;
    private readonly TaskCompletionSource _listening = new(TaskCreationOptions.RunContinuationsAsynchronously);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var options = runtime.Options.Live;
        if (!options.IsActive || options.Transport != LiveTransport.Postgres || runtime.Options.PostgresConnectionString is not { Length: > 0 } cs)
            return;
        var builder = new NpgsqlConnectionStringBuilder(cs) { Pooling = false, KeepAlive = 30, ApplicationName = "keel-live" };
        await using var dataSource = new NpgsqlSlimDataSourceBuilder(builder.ConnectionString).EnableTransportSecurity().Build();
        var delay = TimeSpan.FromSeconds(1);
        var failed = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var connection = await dataSource.OpenConnectionAsync(stoppingToken);
                var telemetryChannel = options.EffectiveTelemetryChannel;
                connection.Notification += (_, e) =>
                {
                    if (e.Channel == telemetryChannel) OnTelemetry(e.Payload);
                    else OnNotification(e.Payload);
                };
                await using (var listen = new NpgsqlCommand($"LISTEN {options.Channel}; LISTEN {telemetryChannel}", connection))
                    await listen.ExecuteNonQueryAsync(stoppingToken);
                LogConnected(logger, options.Channel);
                if (failed) runtime.Live.ResetAll("listener"); // events committed while disconnected were lost
                failed = false;
                delay = TimeSpan.FromSeconds(1);
                _listening.TrySetResult();
                while (!stoppingToken.IsCancellationRequested)
                {
                    if (await connection.WaitAsync(Keepalive, stoppingToken)) continue;
                    await using var ping = new NpgsqlCommand("SELECT 1", connection);
                    await ping.ExecuteScalarAsync(stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                LogLost(logger, ex);
                failed = true;
                runtime.Live.ResetAll("listener");
                var jitter = 1 + (Random.Shared.NextDouble() * 0.4 - 0.2);
                try
                {
                    await Task.Delay(delay * jitter, runtime.Time, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                delay = TimeSpan.FromSeconds(Math.Min(30, delay.TotalSeconds * 2));
            }
        }
    }

    private void OnNotification(string payload)
    {
        if (Keel.Runtime.Alarms.AlarmLiveCodec.IsAlarmPayload(payload))
        {
            if (Keel.Runtime.Alarms.AlarmLiveCodec.Decode(payload) is { } changes) runtime.Live.PublishAlarms(changes);
            else LogMalformed(logger, payload.Length);
            return;
        }
        if (LiveCodec.Decode(payload) is { } batch) runtime.Live.Publish(batch);
        else LogMalformed(logger, payload.Length);
    }

    private void OnTelemetry(string payload)
    {
        if (TelemetryLiveCodec.Decode(payload, runtime.Registry) is { } message) runtime.Live.Telemetry.Deliver(message);
        else LogMalformed(logger, payload.Length);
    }

    [LoggerMessage(EventId = 70, Level = LogLevel.Information, Message = "Keel live listener connected (LISTEN {Channel})")]
    private static partial void LogConnected(ILogger logger, string channel);

    [LoggerMessage(EventId = 71, Level = LogLevel.Warning, Message = "Keel live listener lost its connection; subscribers were reset, reconnecting")]
    private static partial void LogLost(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 73, Level = LogLevel.Warning, Message = "Keel live listener dropped a malformed notification ({Length} characters)")]
    private static partial void LogMalformed(ILogger logger, int length);
}
