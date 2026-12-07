using Keel.Data.Postgres;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Keel.AspNetCore.Events;

/// <summary>
/// Keeps the monthly <c>keel.audit_log</c> partitions ahead of time: at startup and every <see cref="KeelOptions.AuditPartitionInterval"/>
/// it ensures the current month and the next <see cref="KeelOptions.AuditPartitionsAhead"/> months (moving rows that already landed in
/// the DEFAULT partition; see <see cref="AuditPartitions"/>). It needs the owner connection (<c>ConnectionStrings:KeelOwner</c>): the
/// application and dispatcher roles cannot create tables. Without it, warning event 44 is logged once and <c>keel migrate apply</c> /
/// <c>keel audit partitions</c> must run at least monthly. Log events: 44 disabled, 45 partition created, 46 failed (retried next interval).
/// </summary>
public sealed partial class AuditPartitionMaintainer(KeelRuntime runtime, ILogger<AuditPartitionMaintainer> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var options = runtime.Options;
        if (options.AuditPartitionInterval <= TimeSpan.Zero) return;
        if (options.OwnerConnectionString is not { Length: > 0 } cs)
        {
            LogDisabled(logger, KeelOptions.OwnerConnectionStringKey);
            return;
        }
        await using var dataSource = new NpgsqlSlimDataSourceBuilder(cs).EnableTransportSecurity().Build();
        while (!stoppingToken.IsCancellationRequested)
        {
            await RunOnceAsync(dataSource, stoppingToken);
            try
            {
                await Task.Delay(options.AuditPartitionInterval, runtime.Time, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>One maintenance pass (exposed for tests); failures are logged, never thrown.</summary>
    public async Task RunOnceAsync(NpgsqlDataSource owner, CancellationToken cancellationToken)
    {
        try
        {
            foreach (var line in await AuditPartitions.EnsureAsync(owner, runtime.Time.GetUtcNow(), runtime.Options.AuditPartitionsAhead, cancellationToken))
                if (!line.EndsWith(": exists", StringComparison.Ordinal)) LogCreated(logger, line);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogFailed(logger, ex);
        }
    }

    [LoggerMessage(EventId = 44, Level = LogLevel.Warning, Message = "Keel audit partitions are not maintained by the host: {Key} is not configured. Run 'keel migrate apply' or 'keel audit partitions' at least monthly.")]
    private static partial void LogDisabled(ILogger logger, string key);

    [LoggerMessage(EventId = 45, Level = LogLevel.Information, Message = "Keel audit partition {Line}")]
    private static partial void LogCreated(ILogger logger, string line);

    [LoggerMessage(EventId = 46, Level = LogLevel.Error, Message = "Keel audit partition maintenance failed; retrying after the interval.")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
