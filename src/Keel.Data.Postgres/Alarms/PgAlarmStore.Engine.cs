using Keel.Metadata;
using Keel.Runtime.Alarms;
using Keel.Runtime.Audit;
using Npgsql;
using NpgsqlTypes;
using static Keel.Data.Postgres.Users.PgUserDirectory;

namespace Keel.Data.Postgres.Alarms;

/// <summary>What the engine knows about a scope object when (re-)raising: the value and the texts for the message.</summary>
public sealed record AlarmRaise(Guid ScopeId, DateTimeOffset At, double? Value, string? ScopeName, string? Values);

/// <summary>
/// The engine's writes, in a system <see cref="KeelSession"/> of one tenant holding the rule's advisory lock (<see cref="TryLockAsync"/>):
/// raise (new instance, or re-activation of a cleared one that is still unacknowledged: occurrences + 1), clear (active ⇒ cleared,
/// acknowledged ⇒ closed), the rule state (watermark and memory) and the per-tenant instance count. Every transition is audited and
/// recorded in the timeline; duplicates (raise of an active instance, clear of an inactive one) are no-ops.
/// </summary>
public sealed partial class PgAlarmStore
{
    /// <summary>Transaction-level advisory lock on <paramref name="key"/> (e.g. tenant + rule); false when another session holds it.</summary>
    public static async Task<bool> TryLockAsync(KeelSession session, string key, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.RunFrameworkAsync(Command("SELECT pg_try_advisory_xact_lock(hashtextextended($2, 0)) WHERE $1 IS NOT NULL",
            session.User.TenantId, Text(key)), static r => r.GetBoolean(0), ct);
        return rows.Count == 1 && rows[0];
    }

    /// <summary>Waits for the advisory lock on <paramref name="key"/> (bounded by the statement timeout).</summary>
    public static async Task LockKeyAsync(KeelSession session, string key, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        await session.RunFrameworkAsync(Command("SELECT 1 FROM (SELECT pg_advisory_xact_lock(hashtextextended($2, 0))) l WHERE $1 IS NOT NULL",
            session.User.TenantId, Text(key)), static r => r.GetInt32(0), ct);
    }

    /// <summary>The stored memory of <paramref name="ruleId"/> (null = never evaluated).</summary>
    public static async Task<string?> ReadRuleStateAsync(KeelSession session, string ruleId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.RunFrameworkAsync(Command($"SELECT state::text FROM {States} WHERE tenant_id = $1 AND rule_id = $2 FOR UPDATE",
            session.User.TenantId, Text(ruleId)), static r => r.GetString(0), ct);
        return rows.Count == 0 ? null : rows[0];
    }

    public static async Task WriteRuleStateAsync(KeelSession session, string ruleId, DateTimeOffset? watermark, string state, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        await session.RunFrameworkAsync(Command($"""
            INSERT INTO {States} AS s (tenant_id, rule_id, watermark, state) VALUES ($1, $2, $3, $4)
            ON CONFLICT (tenant_id, rule_id) DO UPDATE SET watermark = EXCLUDED.watermark, state = EXCLUDED.state, updated_at = now()
            RETURNING 1
            """, session.User.TenantId, Text(ruleId), NullableTime(watermark), Json(state)), static r => r.GetInt32(0), ct);
    }

    /// <summary>Open instances of <paramref name="ruleId"/> by scope object id.</summary>
    public static async Task<Dictionary<Guid, AlarmInstance>> OpenOfRuleAsync(KeelSession session, string ruleId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var rows = await session.RunFrameworkAsync(Command($"SELECT {Columns} FROM {Alarms} WHERE tenant_id = $1 AND rule_id = $2 AND state < 3",
            session.User.TenantId, Text(ruleId)), Read, ct);
        return rows.ToDictionary(r => r.ScopeId);
    }

    /// <summary>Open instances of the tenant (the <c>MaxInstancesPerTenant</c> guard).</summary>
    public static async Task<long> CountOpenAsync(KeelSession session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        return (await session.RunFrameworkAsync(Command($"SELECT count(*) FROM {Alarms} WHERE tenant_id = $1 AND state < 3",
            session.User.TenantId), static r => r.GetInt64(0), ct))[0];
    }

    /// <summary>Raises the condition of <paramref name="raise"/>.ScopeId: the open instance after the raise and the transition; null when an
    /// active instance already exists (dedup).</summary>
    public static async Task<(AlarmInstance Alarm, AlarmChange Change)?> RaiseAsync(KeelSession session, AlarmRuleDescriptor rule, AlarmRaise raise, AlarmInstance? open,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(raise);
        var tenant = session.User.TenantId;
        if (open is { IsConditionActive: true }) return null;
        AlarmInstance alarm;
        AlarmEventKind kind;
        if (open is not null)
        {
            alarm = (await session.RunFrameworkAsync(Command($"""
                UPDATE {Alarms} SET state = 0, last_raised_at = $3, cleared_at = NULL, occurrences = occurrences + 1, value = $4,
                    scope_name = COALESCE($5, scope_name), message_values = COALESCE($6, message_values), version = version + 1, updated_at = now()
                WHERE tenant_id = $1 AND id = $2 RETURNING {Columns}
                """, tenant, Uuid(open.Id), Time(raise.At), Double(raise.Value), Text(raise.ScopeName), NullableJson(raise.Values)), Read, ct))[0];
            kind = AlarmEventKind.Reraise;
            session.RecordFrameworkAudit(AuditEntity, alarm.Id, AuditOp.Update, AlarmAudit.State(open.State, AlarmState.Active));
        }
        else
        {
            alarm = (await session.RunFrameworkAsync(Command($"""
                INSERT INTO {Alarms} (tenant_id, rule_id, scope_entity_id, scope_id, open_key, severity, state, raised_at, last_raised_at, value,
                    scope_name, message_values)
                VALUES ($1, $2, $3, $4, $4, $5, 0, $6, $6, $7, $8, $9) RETURNING {Columns}
                """, tenant, Text(rule.Id), Text(rule.ScopeEntityId), Uuid(raise.ScopeId), Short((int)rule.Severity), Time(raise.At),
                Double(raise.Value), Text(raise.ScopeName), NullableJson(raise.Values)), Read, ct))[0];
            kind = AlarmEventKind.Raise;
            session.RecordFrameworkAudit(AuditEntity, alarm.Id, AuditOp.Create,
                AlarmAudit.Raised(rule.Id, rule.ScopeEntityId, raise.ScopeId, rule.Severity, raise.Value));
        }
        await InsertEventAsync(session, alarm.Id, raise.At, kind, null, raise.Value, null, ct);
        return (alarm, new AlarmChange(tenant, alarm.Id, rule.Id, kind, alarm.Severity, session.User.UserId));
    }

    /// <summary>Clears the condition of an open instance (acknowledged ⇒ closed); empty when it was not active.</summary>
    public static async Task<IReadOnlyList<AlarmChange>> ClearAsync(KeelSession session, AlarmInstance open, DateTimeOffset at, double? value,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(open);
        if (!open.IsConditionActive) return [];
        var close = open.State == AlarmState.Acknowledged;
        var next = close ? AlarmState.Closed : AlarmState.Cleared;
        await session.RunFrameworkAsync(Command($"""
            UPDATE {Alarms} SET state = $3, cleared_at = $4, closed_at = CASE WHEN $3 = 3 THEN $4 ELSE closed_at END,
                open_key = CASE WHEN $3 = 3 THEN NULL ELSE open_key END, version = version + 1, updated_at = now()
            WHERE tenant_id = $1 AND id = $2 RETURNING 1
            """, session.User.TenantId, Uuid(open.Id), Short((int)next), Time(at)), static r => r.GetInt32(0), ct);
        await InsertEventAsync(session, open.Id, at, AlarmEventKind.Clear, null, value, null, ct);
        var changes = new List<AlarmChange> { new(session.User.TenantId, open.Id, open.RuleId, AlarmEventKind.Clear, open.Severity, session.User.UserId) };
        if (close)
        {
            await InsertEventAsync(session, open.Id, at, AlarmEventKind.Close, null, null, null, ct);
            changes.Add(new(session.User.TenantId, open.Id, open.RuleId, AlarmEventKind.Close, open.Severity, session.User.UserId));
        }
        session.RecordFrameworkAudit(AuditEntity, open.Id, AuditOp.Update, AlarmAudit.State(open.State, next));
        return changes;
    }

    /// <summary><c>SELECT pg_notify(channel, payload)</c> per payload in the session transaction (delivered on COMMIT).</summary>
    public static async Task NotifyAsync(KeelSession session, string channel, IEnumerable<string> payloads, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(payloads);
        foreach (var payload in payloads)
        {
            var command = Command("SELECT 1 FROM (SELECT pg_notify($2, $3)) n WHERE $1 IS NOT NULL", session.User.TenantId, Text(channel),
                new NpgsqlParameter<string> { TypedValue = payload, NpgsqlDbType = NpgsqlDbType.Text });
            await session.RunFrameworkAsync(command, static r => r.GetInt32(0), ct);
        }
    }
}
