using Keel.Data.Postgres.Alarms;
using Keel.Metadata;
using Keel.Runtime.Alarms;

namespace Keel.AspNetCore.Alarms;

public sealed partial class AlarmEngine
{
    /// <summary>Retries of a rule whose lock another evaluator holds (each after <see cref="ReplayRetryDelay"/>).</summary>
    private const int ReplayRetries = 120;
    private static readonly TimeSpan ReplayRetryDelay = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// Re-evaluates every rule of every tenant from scratch, deterministically (demo seeding, tests): each telemetry rule's memory restarts
    /// at <c>InitialLookback</c> (scope objects with an open, uncleared alarm stay active, so they clear normally), and a rule locked by a
    /// running evaluator is retried until it was evaluated once. Use after bulk-loading historic telemetry: a pass that ran before the
    /// readings arrived has already moved the watermark past them.
    /// </summary>
    public async Task ReplayAsync(CancellationToken ct)
    {
        foreach (var tenant in await TenantsAsync(ct))
            foreach (var rule in runtime.AlarmRules.Values)
            {
                if (rule.IsTelemetry) await RestartAsync(tenant, rule, ct);
                for (var attempt = 0; ; attempt++)
                {
                    var result = rule.IsTelemetry ? await EvaluateTelemetryAsync(tenant, rule, ct) : await EvaluateEntityAsync(tenant, rule, null, ct);
                    if (result.Locked || attempt >= ReplayRetries) break;
                    await Task.Delay(ReplayRetryDelay, runtime.Time, ct);
                }
            }
    }

    /// <summary>Resets the stored memory of a telemetry rule (under its lock, waiting for a running evaluation).</summary>
    private async Task RestartAsync(Guid tenant, AlarmRuleDescriptor rule, CancellationToken ct)
    {
        await using var session = OpenSystem(tenant, rule);
        await PgAlarmStore.LockKeyAsync(session, LockKey(tenant, rule), ct);
        var state = new AlarmRuleState();
        foreach (var (scope, alarm) in await PgAlarmStore.OpenOfRuleAsync(session, rule.Id, ct))
            if (alarm.State is AlarmState.Active or AlarmState.Acknowledged)
                state.Scopes[scope] = new AlarmRuleState.ScopeTrack { Active = true };
        await PgAlarmStore.WriteRuleStateAsync(session, rule.Id, null, state.ToJson(), ct);
        await session.CommitAsync(ct);
    }
}
