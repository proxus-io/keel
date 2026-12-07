using System.Diagnostics;
using Keel.Data.Postgres;
using Keel.Events;
using Keel.Runtime.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Keel.AspNetCore.Events;

/// <summary>
/// Delivers outbox events to the registered <see cref="IKeelEventHandler"/>s (at least once). Loop: wait for a local commit pulse or the
/// poll interval, claim a batch on the dispatcher connection (<c>keel_dispatcher</c>, <c>FOR UPDATE SKIP LOCKED</c>, leased), run each
/// event's handler outside any transaction (in an activity linked to the writer's trace), then delete it (fenced by the claimed attempt)
/// or schedule a retry with exponential backoff (min(2^attempts s, 1 h) ± 20 %), dead-lettering after <c>Keel:Outbox:MaxAttempts</c>.
/// Without <c>ConnectionStrings:KeelDispatcher</c> it logs a warning (event 40) and does nothing; without handlers it is idle.
/// Log events: 40 disabled, 41 delivery failed (Warning), 42 dead-lettered (Error), 43 loop error.
/// </summary>
public sealed partial class OutboxDispatcher(KeelRuntime runtime, IServiceProvider services, ILogger<OutboxDispatcher> logger) : BackgroundService
{
    private PgOutboxStore? _store;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var options = runtime.Options;
        var handlers = runtime.Handlers.ToDictionary(h => h.Name, StringComparer.Ordinal);
        if (handlers.Count == 0 || !options.OutboxEnabled) return;
        if (options.DispatcherConnectionString is not { Length: > 0 } cs)
        {
            LogDisabled(logger, KeelOptions.DispatcherConnectionStringKey);
            return;
        }
        await using var dataSource = new NpgsqlSlimDataSourceBuilder(cs).EnableTransportSecurity().Build();
        _store = new PgOutboxStore(dataSource);
        var names = handlers.Keys.Order(StringComparer.Ordinal).ToList();
        while (!stoppingToken.IsCancellationRequested)
        {
            var full = false;
            try
            {
                var batch = await _store.ClaimAsync(names, options.OutboxBatchSize, options.OutboxLease, stoppingToken);
                foreach (var m in batch) await DeliverAsync(handlers[m.Consumer], m, stoppingToken);
                full = batch.Count == options.OutboxBatchSize;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                LogLoopError(logger, ex);
            }
            if (full) continue;
            try
            {
                await runtime.Journal.Signal.WaitAsync(options.OutboxPollInterval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task DeliverAsync(IKeelEventHandler handler, OutboxMessage m, CancellationToken cancellationToken)
    {
        ActivityContext.TryParse(m.TraceParent, null, out var parent);
        using var activity = KeelInstrumentation.Source.StartActivity("keel outbox.deliver", ActivityKind.Consumer, parent);
        activity?.SetTag(KeelInstrumentation.ConsumerTag, m.Consumer);
        activity?.SetTag("keel.outbox.topic", m.Topic);
        var tag = new KeyValuePair<string, object?>(KeelInstrumentation.ConsumerTag, m.Consumer);
        var e = new KeelEvent(m.Id, m.Topic, m.TenantId, m.UserId, m.CreatedAt, m.Attempts, System.Text.Encoding.UTF8.GetBytes(m.Payload), m.TraceParent);
        try
        {
            await handler.HandleAsync(e, new KeelEventContextImpl(runtime, m.TenantId, services), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            KeelInstrumentation.Fail(activity, ex);
            var dead = await _store!.FailAsync(m, ex.GetType().Name + ": " + ex.Message, PgOutboxStore.Backoff(m.Attempts, Random.Shared.NextDouble()),
                runtime.Options.OutboxMaxAttempts, CancellationToken.None);
            if (dead)
            {
                KeelInstrumentation.OutboxDead.Add(1, tag);
                LogDead(logger, m.Consumer, m.Id, m.Attempts, ex);
            }
            else
            {
                KeelInstrumentation.OutboxFailed.Add(1, tag);
                LogFailed(logger, m.Consumer, m.Id, m.Attempts, ex);
            }
            return;
        }
        await _store!.CompleteAsync(m, CancellationToken.None);
        KeelInstrumentation.OutboxDelivered.Add(1, tag);
        KeelInstrumentation.OutboxLag.Record((runtime.Time.GetUtcNow() - m.CreatedAt).TotalSeconds, tag);
    }

    [LoggerMessage(EventId = 40, Level = LogLevel.Warning, Message = "Keel outbox dispatcher disabled: {Key} is not configured; outbox events are not delivered.")]
    private static partial void LogDisabled(ILogger logger, string key);

    [LoggerMessage(EventId = 41, Level = LogLevel.Warning, Message = "Keel outbox event {EventId} for {Consumer} failed (attempt {Attempt}); it will be retried.")]
    private static partial void LogFailed(ILogger logger, string consumer, Guid eventId, int attempt, Exception exception);

    [LoggerMessage(EventId = 42, Level = LogLevel.Error, Message = "Keel outbox event {EventId} for {Consumer} was dead-lettered after {Attempt} attempts.")]
    private static partial void LogDead(ILogger logger, string consumer, Guid eventId, int attempt, Exception exception);

    [LoggerMessage(EventId = 43, Level = LogLevel.Error, Message = "Keel outbox dispatcher loop failed; retrying after the poll interval.")]
    private static partial void LogLoopError(ILogger logger, Exception exception);
}
