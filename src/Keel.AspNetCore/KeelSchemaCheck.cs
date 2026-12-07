using Keel.Data.Postgres.Ddl;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Keel.AspNetCore;

/// <summary>Outcome of comparing the compiled model with the PostgreSQL schema.</summary>
public sealed record SchemaCheckResult(SchemaCheckState State, IReadOnlyList<string> Problems)
{
    public static readonly SchemaCheckResult Skipped = new(SchemaCheckState.Skipped, []);
}

public enum SchemaCheckState
{
    /// <summary>Every table and column of the model exists.</summary>
    Ok,
    /// <summary>The database lacks tables or columns of the model (migrations not applied).</summary>
    Mismatch,
    /// <summary>The database could not be reached.</summary>
    Unavailable,
    /// <summary>Not checked (<see cref="SchemaCheckMode.Off"/>, or no PostgreSQL entities / connection string).</summary>
    Skipped,
}

/// <summary>
/// Startup and readiness check of the PostgreSQL schema against the compiled model (<see cref="PgSchemaVerifier"/>). A success is
/// cached for the process lifetime; a mismatch or an unreachable database is re-checked at most every 30 seconds, so applying the
/// missing migration makes <c>/health/ready</c> green again without a restart.
/// </summary>
public sealed partial class KeelSchemaCheck(KeelRuntime runtime, ILogger<KeelSchemaCheck> logger) : IHostedService
{
    private static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(30);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private (SchemaCheckResult Result, DateTimeOffset At)? _last;

    public async Task<SchemaCheckResult> GetAsync(CancellationToken cancellationToken = default)
    {
        if (_last is { } cached && (cached.Result.State is SchemaCheckState.Ok or SchemaCheckState.Skipped
                                    || runtime.Time.GetUtcNow() - cached.At < RetryAfter))
            return cached.Result;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_last is { } again && runtime.Time.GetUtcNow() - again.At < RetryAfter) return again.Result;
            var result = await RunAsync(cancellationToken);
            _last = (result, runtime.Time.GetUtcNow());
            if (result.State == SchemaCheckState.Mismatch)
                LogMismatch(logger, result.Problems.Count, string.Join("; ", result.Problems));
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<SchemaCheckResult> RunAsync(CancellationToken cancellationToken)
    {
        var options = runtime.Options;
        if (options.SchemaCheck == SchemaCheckMode.Off || options.PostgresConnectionString is null
            || !runtime.Registry.Entities.Any(e => e.Kind == Keel.Metadata.EntityKind.Entity))
            return SchemaCheckResult.Skipped;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            var missing = await PgSchemaVerifier.FindMissingAsync(runtime.Postgres.DataSource.DataSource, runtime.Registry, timeout.Token);
            return new SchemaCheckResult(missing.Count == 0 ? SchemaCheckState.Ok : SchemaCheckState.Mismatch, missing);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested) // never crash the host from a probe
        {
            LogUnavailable(logger, ex.Message);
            return new SchemaCheckResult(SchemaCheckState.Unavailable, [ex.Message]);
        }
    }

    /// <summary><see cref="SchemaCheckMode.Warn"/>: checks in the background and logs; <see cref="SchemaCheckMode.Fail"/>: a mismatch
    /// stops the host (an unreachable database does not — it may be a transient outage).</summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        switch (runtime.Options.SchemaCheck)
        {
            case SchemaCheckMode.Off:
                return;
            case SchemaCheckMode.Fail:
                var result = await GetAsync(cancellationToken);
                if (result.State == SchemaCheckState.Mismatch)
                    throw new InvalidOperationException(
                        "Keel: the PostgreSQL schema does not match the compiled model (run `keel migrate apply`): " + string.Join("; ", result.Problems));
                return;
            default:
                _ = Task.Run(() => GetAsync(CancellationToken.None), CancellationToken.None);
                return;
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(EventId = 10, Level = LogLevel.Error,
        Message = "Keel: the PostgreSQL schema does not match the compiled model ({Count} problems; run `keel migrate apply`): {Problems}")]
    private static partial void LogMismatch(ILogger logger, int count, string problems);

    [LoggerMessage(EventId = 11, Level = LogLevel.Warning, Message = "Keel: the schema check could not reach PostgreSQL: {Reason}")]
    private static partial void LogUnavailable(ILogger logger, string reason);
}
