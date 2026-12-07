using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Keel.AspNetCore.Alarms;

/// <summary>
/// The background alarm evaluator (when <see cref="KeelRuntime.AlarmsActive"/>): every <c>Keel:Alarms:IntervalSeconds</c> a pass over the
/// tenants' telemetry rules, and criteria rules every <c>EntitySweepSeconds</c> (changes reach them sooner through the outbox,
/// <see cref="AlarmEntityHandler"/>). Each node runs it; the per-rule advisory lock makes concurrent passes skip each other.
/// </summary>
internal sealed partial class AlarmEvaluator(KeelRuntime runtime, ILogger<AlarmEvaluator> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!runtime.AlarmsActive) return;
        var options = runtime.Options.Alarms;
        var lastSweep = DateTimeOffset.MinValue;
        await Task.Yield();
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var now = runtime.Time.GetUtcNow();
                var sweep = now - lastSweep >= options.EntitySweep;
                await runtime.AlarmEngine.RunPassAsync(sweep, stoppingToken);
                if (sweep) lastSweep = now;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                LogPassFailed(logger, ex);
            }
            try
            {
                await Task.Delay(options.Interval, runtime.Time, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    [LoggerMessage(EventId = 142, Level = LogLevel.Warning, Message = "Alarm evaluation pass failed")]
    private static partial void LogPassFailed(ILogger logger, Exception exception);
}
