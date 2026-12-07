using Keel.Data.Postgres;
using Keel.Data.Postgres.Alarms;
using Keel.Metadata;
using Keel.Runtime.Alarms;
using Keel.Runtime.Json;
using Keel.Runtime.Sql;
using Microsoft.Extensions.Logging;

namespace Keel.AspNetCore.Alarms;

/// <summary>What one evaluation of a rule in a tenant did (tests, demo seeding, logs).</summary>
public sealed record AlarmPassResult(bool Locked, int Raised, int Cleared, int Skipped, long? WatermarkMs)
{
    public static readonly AlarmPassResult Busy = new(false, 0, 0, 0, null);
}

/// <summary>
/// Evaluates alarm rules for one tenant at a time. Every evaluation is one PostgreSQL transaction of a system session (the tenant's row
/// level security applies) that first takes the transaction-level advisory lock <c>keel.alarm:{tenant}:{rule}</c> (another node holding it
/// ⇒ skipped this time, so nodes never evaluate a rule concurrently), then reads the rule memory, applies the transitions (raise / clear,
/// each audited and recorded in the timeline), stores the memory and announces the transitions (NOTIFY in the transaction or, for the
/// local transport, after COMMIT). Telemetry rules read ClickHouse aggregates from the watermark (<see cref="EvaluateTelemetryAsync"/>);
/// criteria rules compare the matching objects with the open alarms (<see cref="EvaluateEntityAsync"/>).
/// </summary>
public sealed partial class AlarmEngine(KeelRuntime runtime, IServiceProvider? services = null)
{
    private const int LoadChunk = 200;
    private KeelAlarmOptions Options => runtime.Options.Alarms;

    /// <summary>The tenants to evaluate: the configured ones plus the user directory's non-suspended tenants.</summary>
    public async Task<IReadOnlyList<Guid>> TenantsAsync(CancellationToken ct)
    {
        var tenants = new List<Guid>(Options.Tenants);
        foreach (var t in await runtime.AlarmStore.TenantsAsync(ct))
            if (!tenants.Contains(t)) tenants.Add(t);
        return tenants;
    }

    /// <summary>
    /// Evaluates every rule for every tenant once (telemetry rules always; criteria rules when <paramref name="entityRules"/>). Failures of
    /// one rule are logged and do not stop the others.
    /// </summary>
    public async Task RunPassAsync(bool entityRules, CancellationToken ct)
    {
        foreach (var tenant in await TenantsAsync(ct))
            foreach (var rule in runtime.AlarmRules.Values)
            {
                if (!rule.IsTelemetry && !entityRules) continue;
                ct.ThrowIfCancellationRequested();
                try
                {
                    var result = rule.IsTelemetry
                        ? await EvaluateTelemetryAsync(tenant, rule, ct)
                        : await EvaluateEntityAsync(tenant, rule, null, ct);
                    if (result.Skipped > 0) LogSkipped(runtime.Logger, rule.Id, tenant, result.Skipped);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    LogRuleFailed(runtime.Logger, rule.Id, tenant, ex);
                }
            }
    }

    /// <summary>
    /// Criteria rule: objects that match the rule criteria get an active alarm; open alarms whose object no longer matches (or was deleted)
    /// are cleared. <paramref name="ids"/> limits the check to these objects (outbox changes); null checks all objects (sweep, for
    /// time-based criteria).
    /// </summary>
    public async Task<AlarmPassResult> EvaluateEntityAsync(Guid tenant, AlarmRuleDescriptor rule, IReadOnlyCollection<Guid>? ids, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (rule.IsTelemetry || runtime.Registry.Find(rule.EntityId) is not { } entity || rule.Criteria is null) return new(true, 0, 0, 0, null);
        await using var session = OpenSystem(tenant, rule);
        var key = LockKey(tenant, rule);
        // The outbox handler waits (its changes must not be lost); the periodic sweep skips a rule another node is evaluating.
        if (ids is null)
        {
            if (!await PgAlarmStore.TryLockAsync(session, key, ct)) return AlarmPassResult.Busy;
        }
        else await PgAlarmStore.LockKeyAsync(session, key, ct);
        var criteria = CriteriaJson.Parse(rule.Criteria);
        var matching = new Dictionary<Guid, SessionEntry>();
        if (ids is null)
        {
            Guid? after = null;
            while (true)
            {
                var page = await session.LoadManyAsync(entity, new SessionLoad { Filter = criteria, AfterKey = after, Take = LoadChunk }, ct);
                foreach (var e in page) matching[e.Key] = e;
                if (page.Count < LoadChunk || matching.Count > Options.MaxScopesPerRule) break;
                after = page[^1].Key;
            }
        }
        else
            foreach (var chunk in ids.Distinct().Chunk(LoadChunk))
                foreach (var e in await session.LoadManyAsync(entity, new SessionLoad { Ids = chunk, Filter = criteria, Take = chunk.Length }, ct))
                    matching[e.Key] = e;
        var open = await PgAlarmStore.OpenOfRuleAsync(session, rule.Id, ct);
        var budget = Options.MaxInstancesPerTenant - await PgAlarmStore.CountOpenAsync(session, ct);
        var changes = new List<AlarmChange>();
        int raised = 0, cleared = 0, skipped = 0;
        var now = session.Now;
        foreach (var (id, entry) in matching.OrderBy(kv => kv.Key))
        {
            var current = open.GetValueOrDefault(id);
            if (current is { IsConditionActive: true }) continue;
            if (current is null && budget <= 0)
            {
                skipped++;
                continue;
            }
            var values = PgAlarmStore.Values(entry);
            var raise = new AlarmRaise(id, now, null, DisplayText(entity, values), MessageValues(rule, entity, values));
            if (await PgAlarmStore.RaiseAsync(session, rule, raise, current, ct) is { } r)
            {
                changes.Add(r.Change);
                raised++;
                if (current is null) budget--;
            }
        }
        foreach (var (scope, alarm) in open)
        {
            if (!alarm.IsConditionActive || matching.ContainsKey(scope) || (ids is not null && !ids.Contains(scope))) continue;
            var c = await PgAlarmStore.ClearAsync(session, alarm, now, null, ct);
            changes.AddRange(c);
            if (c.Count > 0) cleared++;
        }
        await PgAlarmStore.WriteRuleStateAsync(session, rule.Id, now, "{}", ct);
        await CommitAsync(session, changes, ct);
        return new(true, raised, cleared, skipped, null);
    }

    private KeelSession OpenSystem(Guid tenant, AlarmRuleDescriptor rule) =>
        // No logger: a system session logs every creation (event 20); the evaluator runs every few seconds per rule and tenant.
        KeelSession.CreateSystem(runtime.Postgres, tenant, "alarm evaluation " + rule.Id, runtime.Time.GetUtcNow(), services);

    private static string LockKey(Guid tenant, AlarmRuleDescriptor rule) => "keel.alarm:" + tenant.ToString("N") + ":" + rule.Id;

    private async Task CommitAsync(KeelSession session, List<AlarmChange> changes, CancellationToken ct)
    {
        await runtime.NotifyAlarmsAsync(session, changes, ct);
        await session.CommitAsync(ct);
        runtime.PublishAlarmsAfterCommit(changes);
    }

    /// <summary>The scope object's display text (≤ 200 characters), or null.</summary>
    private static string? DisplayText(EntityDescriptor entity, IReadOnlyList<Keel.Runtime.Query.TypedValue> values)
    {
        if (entity.DisplayIndex < 0 || entity.DisplayIndex >= values.Count || values[entity.DisplayIndex].IsNull) return null;
        var text = values[entity.DisplayIndex].ToString();
        return text.Length <= 200 ? text : text[..200];
    }

    /// <summary>The values of the members the rule's message names (<c>{Member}</c>), as text (masked per caller when read).</summary>
    private static string? MessageValues(AlarmRuleDescriptor rule, EntityDescriptor entity, IReadOnlyList<Keel.Runtime.Query.TypedValue> values)
    {
        if (rule.Message is not { Length: > 0 } message) return null;
        var pairs = new List<KeyValuePair<string, string?>>();
        foreach (var m in entity.Members)
        {
            if (m.Index >= values.Count || message.IndexOf("{" + m.Name + "}", StringComparison.Ordinal) < 0) continue;
            var v = values[m.Index];
            var text = v.IsNull ? null : v.ToString();
            pairs.Add(new(m.Name, text is { Length: > 200 } ? text[..200] : text));
        }
        return pairs.Count == 0 ? null : AlarmJson.WriteValues(pairs);
    }

    [LoggerMessage(EventId = 140, Level = LogLevel.Warning, Message = "Alarm rule {RuleId} failed for tenant {TenantId}")]
    private static partial void LogRuleFailed(ILogger logger, string ruleId, Guid tenantId, Exception exception);

    [LoggerMessage(EventId = 141, Level = LogLevel.Warning,
        Message = "Alarm rule {RuleId} skipped {Count} raise(s) for tenant {TenantId} (Keel:Alarms:MaxInstancesPerTenant / MaxScopesPerRule)")]
    private static partial void LogSkipped(ILogger logger, string ruleId, Guid tenantId, int count);
}
