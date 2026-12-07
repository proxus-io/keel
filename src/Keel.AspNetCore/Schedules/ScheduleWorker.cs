using Keel.Data.Postgres.BusinessTime;
using Keel.Data.Postgres.Schedules;
using Keel.Runtime.Query;
using Keel.Runtime.Schedules;
using Keel.Runtime.Security;
using Keel.Runtime.Settings;
using Keel.Runtime.Time;
using Keel.Security;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Keel.AspNetCore.Schedules;

/// <summary>
/// The schedule runner of every node (when <see cref="KeelRuntime.SchedulesActive"/>): every <c>Keel:Schedules:PollSeconds</c> it claims due
/// schedules of all tenants (<see cref="PgScheduleStore.ClaimDueAsync"/>: <c>FOR UPDATE SKIP LOCKED</c>, the next occurrence is stored in
/// the claiming transaction, so nodes never run one occurrence twice and a schedule missed during downtime runs once) and runs them one
/// after another. A failure is recorded on the schedule; consecutive failures pause it.
/// </summary>
public sealed partial class ScheduleWorker(KeelRuntime runtime, IServiceProvider services, ILogger<ScheduleWorker> logger) : BackgroundService
{
    private readonly ScheduleRunner _runner = new(runtime, services);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!runtime.SchedulesActive) return;
        await Task.Yield();
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                while (await TickAsync(stoppingToken) >= runtime.Options.Schedules.BatchSize) { }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                LogTickFailed(logger, ex);
            }
            try
            {
                await Task.Delay(runtime.Options.Schedules.Poll, runtime.Time, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>Claims and runs one batch of due schedules; returns how many were claimed.</summary>
    public async Task<int> TickAsync(CancellationToken ct)
    {
        var now = runtime.Time.GetUtcNow();
        var claimed = await runtime.ScheduleStore.ClaimDueAsync(now, runtime.Options.Schedules.BatchSize,
            s => runtime.NextRunAsync(s.TenantId, s.OwnerId, s.Recurrence, now, ct), ct);
        foreach (var s in claimed)
        {
            ct.ThrowIfCancellationRequested();
            await RunAndRecordAsync(s, ct);
        }
        return claimed.Count;
    }

    /// <summary>Runs one schedule and stores the outcome (also used by "run now").</summary>
    public async Task<ScheduleRunResult> RunAndRecordAsync(StoredSchedule s, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(s);
        ScheduleRunResult result;
        try
        {
            result = await _runner.RunAsync(s, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            LogRunFailed(logger, s.Id, s.TenantId, ex);
            result = new ScheduleRunResult(ScheduleRunStatus.Failed, "The run failed.", 0,
                Pause: s.Failures + 1 >= runtime.Options.Schedules.MaxFailures ? SchedulePause.Failures : null);
        }
        await runtime.ScheduleStore.FinishAsync(s, result.Status, result.Message, result.StateJson, result.Pause, runtime.Time.GetUtcNow(), ct);
        return result;
    }

    [LoggerMessage(EventId = 150, Level = LogLevel.Warning, Message = "Schedule runner pass failed")]
    private static partial void LogTickFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 151, Level = LogLevel.Warning, Message = "Schedule {ScheduleId} of tenant {TenantId} failed")]
    private static partial void LogRunFailed(ILogger logger, Guid scheduleId, Guid tenantId, Exception exception);
}
