using Keel.Runtime.Live;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Keel.AspNetCore.Live;

/// <summary>
/// Runs the node's live telemetry loop every 50 ms: <see cref="TelemetryLiveBus.Drain"/> then <see cref="TelemetryLiveBus.Tick"/> (one
/// thread owns every coalescer). With <c>Keel:Live:Transport=postgres</c> it also relays between nodes on <c>TelemetryChannel</c> with
/// non-transactional <c>pg_notify</c> (a small dedicated pool, never the request's connection): every 10 s (and whenever the set changes)
/// it announces the (tenant, entity) pairs this node has subscribers for; once per second it publishes the rows other nodes asked for
/// (<see cref="TelemetryLiveCodec"/>, ≤ 7900 B per payload, at most 4 payloads per pair, else a gap so remote subscribers backfill).
/// <see cref="LiveListener"/> feeds the notifications of other nodes back into the bus. Failures are logged (event 74) and never reach
/// ingest. Transport <c>local</c> = in-process only.
/// </summary>
public sealed partial class TelemetryLiveService(KeelRuntime runtime, ILogger<TelemetryLiveService> logger) : BackgroundService
{
    public static readonly TimeSpan Period = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan RelayPeriod = TimeSpan.FromSeconds(1), AnnouncePeriod = TimeSpan.FromSeconds(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var options = runtime.Options.Live;
        if (!options.IsActive) return;
        var bus = runtime.Live.Telemetry;
        NpgsqlDataSource? notify = null;
        if (options.Transport == LiveTransport.Postgres && runtime.Options.PostgresConnectionString is { Length: > 0 } cs)
        {
            var builder = new NpgsqlConnectionStringBuilder(cs) { MaxPoolSize = 2, ApplicationName = "keel-live-telemetry" };
            notify = new NpgsqlSlimDataSourceBuilder(builder.ConnectionString).EnableTransportSecurity().Build();
            bus.RelayEnabled = true;
        }
        try
        {
            using var timer = new PeriodicTimer(Period);
            DateTimeOffset lastRelay = default, lastAnnounce = default;
            var announced = -1;
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                var now = runtime.Time.GetUtcNow();
                try
                {
                    bus.Drain(now);
                    bus.Tick(now);
                    if (notify is null) continue;
                    if (now - lastRelay >= RelayPeriod)
                    {
                        lastRelay = now;
                        await RelayAsync(notify, options.EffectiveTelemetryChannel, bus, stoppingToken);
                    }
                    if (bus.Count > 0 && (bus.KeysVersion != announced || now - lastAnnounce >= AnnouncePeriod))
                    {
                        announced = bus.KeysVersion;
                        lastAnnounce = now;
                        foreach (var payload in TelemetryLiveCodec.EncodeInterest(bus.Node, [.. bus.LocalKeys]))
                            await NotifyAsync(notify, options.EffectiveTelemetryChannel, payload, stoppingToken);
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    LogFailed(logger, ex);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            bus.RelayEnabled = false;
            if (notify is not null) await notify.DisposeAsync();
        }
    }

    private static async Task RelayAsync(NpgsqlDataSource notify, string channel, TelemetryLiveBus bus, CancellationToken cancellationToken)
    {
        foreach (var (tenant, entity, rows, gapFrom) in bus.TakeRelay())
        {
            var payloads = gapFrom is null ? TelemetryLiveCodec.EncodeRows(bus.Node, new TelemetryLiveRows(tenant, entity, rows)) : null;
            payloads ??= [TelemetryLiveCodec.EncodeGap(bus.Node, tenant, entity.Id, gapFrom ?? Earliest(entity, rows))];
            foreach (var payload in payloads) await NotifyAsync(notify, channel, payload, cancellationToken);
        }
    }

    private static long Earliest(Keel.Metadata.EntityDescriptor entity, List<Keel.Runtime.Query.TypedValue[]> rows) =>
        rows.Where(r => entity.TimeIndex >= 0 && !r[entity.TimeIndex].IsNull).Select(r => r[entity.TimeIndex].AsDateTime.ToUnixTimeMilliseconds())
            .DefaultIfEmpty(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()).Min();

    private static async Task NotifyAsync(NpgsqlDataSource notify, string channel, string payload, CancellationToken cancellationToken)
    {
        await using var command = notify.CreateCommand("SELECT pg_notify($1, $2)");
        command.Parameters.Add(new NpgsqlParameter { Value = channel });
        command.Parameters.Add(new NpgsqlParameter { Value = payload });
        await command.ExecuteNonQueryAsync(cancellationToken);
        Keel.Runtime.Diagnostics.KeelInstrumentation.LiveNotifyBytes.Record(System.Text.Encoding.UTF8.GetByteCount(payload));
    }

    [LoggerMessage(EventId = 74, Level = LogLevel.Warning, Message = "Keel live telemetry loop failed; continuing")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
