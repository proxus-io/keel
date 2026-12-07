using Keel.Runtime;
using Keel.Runtime.Alarms;
using Keel.Runtime.Audit;
using Keel.Runtime.I18n;
using Npgsql;
using static Keel.Data.Postgres.Users.PgUserDirectory;

namespace Keel.Data.Postgres.Alarms;

/// <summary>An alarm after a command and the transitions to announce (after COMMIT, or by NOTIFY inside the transaction).</summary>
public sealed record AlarmCommandResult(AlarmInstance Alarm, IReadOnlyList<AlarmChange> Changes);

/// <summary>
/// User commands on alarms, inside a <see cref="KeelSession"/> transaction (row locked FOR UPDATE, every change audited as
/// <see cref="AuditEntity"/> and recorded in the timeline). The caller checks visibility and the capability first; the store enforces the
/// lifecycle: acknowledging an active alarm keeps it open, acknowledging a cleared one closes it; closed alarms take only comments (409
/// <c>keel.alarms.closed</c> otherwise).
/// </summary>
public sealed partial class PgAlarmStore
{
    public static async Task<AlarmCommandResult> AcknowledgeAsync(KeelSession session, Guid id, string? comment, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var alarm = await LockAsync(session, id, ct);
        if (alarm.State == AlarmState.Closed) throw Conflict(AlarmMessageCodes.Closed);
        var now = session.Now;
        var changes = new List<AlarmChange>();
        if (alarm.State == AlarmState.Acknowledged)
        {
            if (comment is null) return new(alarm, []);
            await InsertEventAsync(session, id, now, AlarmEventKind.Comment, comment, null, null, ct);
            session.RecordFrameworkAudit(AuditEntity, id, AuditOp.Update, AlarmAudit.Comment(comment));
            changes.Add(Change(session, alarm, AlarmEventKind.Comment));
            return new(alarm, changes);
        }
        var close = alarm.State == AlarmState.Cleared;
        var next = close ? AlarmState.Closed : AlarmState.Acknowledged;
        var updated = await UpdateAsync(session, $"""
            UPDATE {Alarms} SET state = $3, acked_at = $4, acked_by = $5, closed_at = CASE WHEN $3 = 3 THEN $4 ELSE closed_at END,
                open_key = CASE WHEN $3 = 3 THEN NULL ELSE open_key END, version = version + 1, updated_at = now()
            WHERE tenant_id = $1 AND id = $2 RETURNING {Columns}
            """, ct, Uuid(id), Short((int)next), Time(now), Uuid(session.User.UserId));
        await InsertEventAsync(session, id, now, AlarmEventKind.Acknowledge, comment, null, null, ct);
        changes.Add(Change(session, alarm, AlarmEventKind.Acknowledge));
        if (close)
        {
            await InsertEventAsync(session, id, now, AlarmEventKind.Close, null, null, null, ct);
            changes.Add(Change(session, alarm, AlarmEventKind.Close));
        }
        session.RecordFrameworkAudit(AuditEntity, id, AuditOp.Update, AlarmAudit.State(alarm.State, next, comment));
        return new(updated, changes);
    }

    public static async Task<AlarmCommandResult> ShelveAsync(KeelSession session, Guid id, DateTimeOffset until, string? comment, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var alarm = await LockAsync(session, id, ct);
        if (alarm.State == AlarmState.Closed) throw Conflict(AlarmMessageCodes.Closed);
        var updated = await UpdateAsync(session, $"""
            UPDATE {Alarms} SET shelved_until = $3, version = version + 1, updated_at = now() WHERE tenant_id = $1 AND id = $2 RETURNING {Columns}
            """, ct, Uuid(id), Time(until));
        await InsertEventAsync(session, id, session.Now, AlarmEventKind.Shelve, comment, null, until, ct);
        session.RecordFrameworkAudit(AuditEntity, id, AuditOp.Update, AlarmAudit.Shelved(alarm.ShelvedUntil, until, comment));
        return new(updated, [Change(session, alarm, AlarmEventKind.Shelve)]);
    }

    public static async Task<AlarmCommandResult> UnshelveAsync(KeelSession session, Guid id, string? comment, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var alarm = await LockAsync(session, id, ct);
        if (!alarm.IsShelved(session.Now)) throw Conflict(AlarmMessageCodes.NotShelved);
        var updated = await UpdateAsync(session, $"""
            UPDATE {Alarms} SET shelved_until = NULL, version = version + 1, updated_at = now() WHERE tenant_id = $1 AND id = $2 RETURNING {Columns}
            """, ct, Uuid(id));
        await InsertEventAsync(session, id, session.Now, AlarmEventKind.Unshelve, comment, null, null, ct);
        session.RecordFrameworkAudit(AuditEntity, id, AuditOp.Update, AlarmAudit.Shelved(alarm.ShelvedUntil, null, comment));
        return new(updated, [Change(session, alarm, AlarmEventKind.Unshelve)]);
    }

    public static async Task<AlarmCommandResult> CommentAsync(KeelSession session, Guid id, string comment, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrEmpty(comment);
        var alarm = await LockAsync(session, id, ct);
        await InsertEventAsync(session, id, session.Now, AlarmEventKind.Comment, comment, null, null, ct);
        session.RecordFrameworkAudit(AuditEntity, id, AuditOp.Update, AlarmAudit.Comment(comment));
        return new(alarm, [Change(session, alarm, AlarmEventKind.Comment)]);
    }

    /// <summary>Locks and reads an alarm of the session's tenant (404 when there is none).</summary>
    private static async Task<AlarmInstance> LockAsync(KeelSession session, Guid id, CancellationToken ct)
    {
        var rows = await session.RunFrameworkAsync(Command($"SELECT {Columns} FROM {Alarms} WHERE tenant_id = $1 AND id = $2 FOR UPDATE",
            session.User.TenantId, Uuid(id)), Read, ct);
        return rows.Count == 0 ? throw new KeelNotFoundException() : rows[0];
    }

    private static async Task<AlarmInstance> UpdateAsync(KeelSession session, string sql, CancellationToken ct, params NpgsqlParameter[] parameters) =>
        (await session.RunFrameworkAsync(Command(sql, session.User.TenantId, parameters), Read, ct))[0];

    internal static async Task InsertEventAsync(KeelSession session, Guid alarmId, DateTimeOffset at, AlarmEventKind kind, string? comment,
        double? value, DateTimeOffset? shelvedUntil, CancellationToken ct)
    {
        var system = session.IsSystem;
        await session.RunFrameworkAsync(Command($"""
            INSERT INTO {Events} (tenant_id, alarm_id, at, kind, user_id, user_name, comment, value, shelved_until)
            VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9) RETURNING 1
            """, session.User.TenantId, Uuid(alarmId), Time(at), Short((int)kind), NullableUuid(system ? null : session.User.UserId),
            Text(system ? null : Clip(session.User.UserName, 200)), Text(comment), Double(value), NullableTime(shelvedUntil)),
            static r => r.GetInt32(0), ct);
    }

    private static string Clip(string value, int max) => value.Length <= max ? value : value[..max];

    private static AlarmChange Change(KeelSession session, AlarmInstance alarm, AlarmEventKind kind) =>
        new(session.User.TenantId, alarm.Id, alarm.RuleId, kind, alarm.Severity, session.User.UserId);

    private static KeelException Conflict(string code) => new AlarmConflictException(code);
}

/// <summary>409 for a command the alarm's lifecycle does not allow (<see cref="AlarmMessageCodes"/>).</summary>
public sealed class AlarmConflictException(string code) : KeelException(409, MessageCodes.Template(code))
{
    public override string? Code { get; init; } = code;
}
