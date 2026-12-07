using System.Text.Json;
using Keel.Runtime;
using Keel.Runtime.Audit;
using Keel.Runtime.Query;
using Keel.Runtime.Schedules;
using Npgsql;
using NpgsqlTypes;

namespace Keel.Data.Postgres.Schedules;

/// <summary>
/// Data access for <c>keel.schedule</c> (<see cref="Ddl.PgScheduleTables"/>). User reads and writes run with the caller's tenant and user
/// (owner policy: another user's schedule is "not found"); <c>all</c> opens the tenant's rows for administrators. Writes run in a
/// <see cref="KeelSession"/> (view-as sessions cannot write), lock the row, check the version (409) and are audited as <c>Keel.Schedule</c>.
/// The runner claims due rows of every tenant (<see cref="ClaimDueAsync"/>).
/// </summary>
public sealed class PgScheduleStore(KeelPostgresDataSource dataSource)
{
    public const string AuditEntity = "Keel.Schedule";
    private const string Table = "keel.schedule";
    private const string Columns = "tenant_id, id, owner_id, owner_name, kind, name, enabled, paused_reason, source::text, format, recurrence::text, " +
        "recipients::text, email, state::text, next_run_at, last_run_at, last_status, last_message, failures, version, created_at, updated_at";
    private const string OwnerScope = "SELECT set_config('app.owner_scope', 'all', true)";

    /// <summary>The caller's schedules, or (<paramref name="all"/>) every schedule of the tenant; newest first.</summary>
    public Task<List<StoredSchedule>> ListAsync(CriteriaContext ctx, bool all, CancellationToken ct = default) =>
        ReadAsync(ctx, all, $"SELECT {Columns} FROM {Table} WHERE tenant_id = $1 {(all ? "" : "AND owner_id = $2")} ORDER BY created_at DESC LIMIT 1000", [], ct);

    /// <summary>The visible schedule <paramref name="id"/>, or null.</summary>
    public async Task<StoredSchedule?> GetAsync(CriteriaContext ctx, Guid id, bool all, CancellationToken ct = default) =>
        (await ReadAsync(ctx, all, $"SELECT {Columns} FROM {Table} WHERE tenant_id = $1 AND id = $3 {(all ? "" : "AND owner_id = $2")}", [Uuid(id)], ct))
        .FirstOrDefault();

    /// <summary>How many schedules the caller owns.</summary>
    public async Task<long> CountOwnAsync(CriteriaContext ctx, CancellationToken ct = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(dataSource.ContextCommand(ctx));
        batch.BatchCommands.Add(Command($"SELECT count(*) FROM {Table} WHERE tenant_id = $1 AND owner_id = $2", ctx.TenantId, Uuid(ctx.UserId)));
        await using var reader = await batch.ExecuteReaderAsync(ct);
        await reader.NextResultAsync(ct);
        return await reader.ReadAsync(ct) ? reader.GetInt64(0) : 0;
    }

    /// <summary>Creates a schedule of the session's user (audited). Returns the id.</summary>
    public static async Task<Guid> CreateAsync(KeelSession session, ScheduleInput input, DateTimeOffset? nextRun, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(input);
        var user = session.User;
        var id = (await session.RunFrameworkAsync(Command($"""
            INSERT INTO {Table} (tenant_id, owner_id, owner_name, kind, name, enabled, paused_reason, source, format, recurrence, recipients, email, next_run_at)
            VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13) RETURNING id
            """, user.TenantId, [Uuid(user.UserId), Text(Clip(user.UserName, 200)), .. Values(input, nextRun)]), static r => r.GetGuid(0), ct))[0];
        session.RecordFrameworkAudit(AuditEntity, id, AuditOp.Create, Changes(null, input));
        return id;
    }

    /// <summary>Replaces the definition of the caller's own schedule (404 / 409); the subscription memory starts over. Audited.</summary>
    public static async Task UpdateAsync(KeelSession session, Guid id, ScheduleInput input, DateTimeOffset? nextRun, long? expectedVersion,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(input);
        var current = await LockAsync(session, id, expectedVersion, all: false, ct);
        await session.RunFrameworkAsync(Command($"""
            UPDATE {Table} SET kind = $3, name = $4, enabled = $5, paused_reason = $6, source = $7, format = $8, recurrence = $9, recipients = $10,
            email = $11, next_run_at = $12, state = '{"{}"}'::jsonb, failures = 0, version = version + 1, updated_at = now()
            WHERE tenant_id = $1 AND id = $2 RETURNING id
            """, session.User.TenantId, [Uuid(id), .. Values(input, nextRun)]), static r => r.GetGuid(0), ct);
        session.RecordFrameworkAudit(AuditEntity, id, AuditOp.Update, Changes(current, input));
    }

    /// <summary>Pauses or resumes (<paramref name="all"/>: an administrator acting on any schedule of the tenant). Audited.</summary>
    public static async Task SetEnabledAsync(KeelSession session, Guid id, bool enabled, DateTimeOffset? nextRun, bool all, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var current = await LockAsync(session, id, null, all, ct);
        await session.RunFrameworkAsync(Command($"""
            UPDATE {Table} SET enabled = $3, paused_reason = $4, next_run_at = $5, failures = 0, version = version + 1, updated_at = now()
            WHERE tenant_id = $1 AND id = $2 RETURNING id
            """, session.User.TenantId, Uuid(id), Bool(enabled), NullableText(enabled ? null : SchedulePause.Manual), Time(nextRun)),
            static r => r.GetGuid(0), ct);
        session.RecordFrameworkAudit(AuditEntity, id, AuditOp.Update,
            "[{\"m\":\"enabled\",\"o\":" + (current.Enabled ? "true" : "false") + ",\"n\":" + (enabled ? "true" : "false") + "}]");
    }

    /// <summary>Deletes the schedule (own, or any of the tenant with <paramref name="all"/>). Audited.</summary>
    public static async Task DeleteAsync(KeelSession session, Guid id, long? expectedVersion, bool all, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var current = await LockAsync(session, id, expectedVersion, all, ct);
        await session.RunFrameworkAsync(Command($"DELETE FROM {Table} WHERE tenant_id = $1 AND id = $2 RETURNING id", session.User.TenantId, Uuid(id)),
            static r => r.GetGuid(0), ct);
        session.RecordFrameworkAudit(AuditEntity, id, AuditOp.Delete, Changes(current, null));
    }

    /// <summary>The row, locked for the transaction; 404 when missing or not visible, 409 on a version mismatch.</summary>
    public static async Task<StoredSchedule> LockAsync(KeelSession session, Guid id, long? expectedVersion, bool all, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (all) await session.RunFrameworkAsync(new NpgsqlBatchCommand(OwnerScope), static _ => 0, ct);
        var rows = await session.RunFrameworkAsync(Command($"SELECT {Columns} FROM {Table} WHERE tenant_id = $1 AND id = $2 FOR UPDATE",
            session.User.TenantId, Uuid(id)), Read, ct);
        if (rows.Count == 0) throw new KeelNotFoundException();
        if (expectedVersion is { } e && e != rows[0].Version) throw new KeelConcurrencyException();
        return rows[0];
    }

    /// <summary>
    /// Claims up to <paramref name="take"/> due schedules of every non-suspended tenant in one short transaction (<c>FOR UPDATE SKIP LOCKED</c>:
    /// rows another node holds are skipped) and moves each to its next occurrence after <paramref name="now"/> (<paramref name="next"/>), so a
    /// schedule missed during downtime runs once, not once per missed occurrence, and no other node claims the same occurrence.
    /// </summary>
    public async Task<List<StoredSchedule>> ClaimDueAsync(DateTimeOffset now, int take, Func<StoredSchedule, Task<DateTimeOffset?>> next,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(next);
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        var claimed = new List<StoredSchedule>();
        await using (var batch = new NpgsqlBatch(connection, transaction))
        {
            batch.BatchCommands.Add(new NpgsqlBatchCommand(RunnerContext));
            var select = new NpgsqlBatchCommand($"""
                SELECT {Columns} FROM {Table} s WHERE s.enabled AND s.next_run_at <= $1
                AND NOT EXISTS (SELECT 1 FROM keel.tenants t WHERE t.tenant_id = s.tenant_id AND t.suspended)
                ORDER BY s.next_run_at LIMIT $2 FOR UPDATE OF s SKIP LOCKED
                """);
            select.Parameters.Add(Time(now));
            select.Parameters.Add(new NpgsqlParameter<int> { TypedValue = take, NpgsqlDbType = NpgsqlDbType.Integer });
            batch.BatchCommands.Add(select);
            await using var reader = await batch.ExecuteReaderAsync(ct);
            await reader.NextResultAsync(ct);
            while (await reader.ReadAsync(ct)) claimed.Add(Read(reader));
        }
        foreach (var s in claimed)
        {
            await using var update = new NpgsqlCommand($"UPDATE {Table} SET next_run_at = $3, last_run_at = $4 WHERE tenant_id = $1 AND id = $2",
                connection, transaction);
            update.Parameters.Add(Uuid(s.TenantId));
            update.Parameters.Add(Uuid(s.Id));
            update.Parameters.Add(Time(await next(s)));
            update.Parameters.Add(Time(now));
            await update.ExecuteNonQueryAsync(ct);
        }
        await transaction.CommitAsync(ct);
        return claimed;
    }

    /// <summary>Records the outcome of a run (and the subscription memory); <paramref name="pause"/> disables the schedule with a reason.</summary>
    public async Task FinishAsync(StoredSchedule schedule, ScheduleRunStatus status, string? message, string? stateJson, string? pause,
        DateTimeOffset now, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(new NpgsqlBatchCommand(RunnerContext));
        var update = new NpgsqlBatchCommand($"""
            UPDATE {Table} SET last_status = $3, last_message = left($4, 1000), last_run_at = $5, state = COALESCE($6, state),
            failures = CASE WHEN $3 = {(int)ScheduleRunStatus.Failed} THEN failures + 1 ELSE 0 END,
            enabled = enabled AND $7::text IS NULL, paused_reason = COALESCE($7, paused_reason)
            WHERE tenant_id = $1 AND id = $2
            """);
        update.Parameters.Add(Uuid(schedule.TenantId));
        update.Parameters.Add(Uuid(schedule.Id));
        update.Parameters.Add(new NpgsqlParameter<short> { TypedValue = (short)status, NpgsqlDbType = NpgsqlDbType.Smallint });
        update.Parameters.Add(NullableText(message));
        update.Parameters.Add(Time(now));
        update.Parameters.Add(stateJson is null ? new NpgsqlParameter { Value = DBNull.Value, NpgsqlDbType = NpgsqlDbType.Jsonb } : Json(stateJson));
        update.Parameters.Add(NullableText(pause));
        batch.BatchCommands.Add(update);
        await batch.ExecuteNonQueryAsync(ct);
    }

    /// <summary>The runner's transaction context: every tenant's schedules (and the tenant directory's suspension flags).</summary>
    private const string RunnerContext = "SELECT set_config('app.tenant_id', '', true), set_config('app.user_id', '00000000-0000-0000-0000-000000000000', true), " +
        "set_config('app.scheduler', 'on', true), set_config('app.owner_scope', 'all', true), set_config('app.operator', 'on', true)";

    private static NpgsqlParameter[] Values(ScheduleInput input, DateTimeOffset? nextRun) =>
    [
        new NpgsqlParameter<short> { TypedValue = (short)input.Kind, NpgsqlDbType = NpgsqlDbType.Smallint },
        Text(input.Name), Bool(input.Enabled), NullableText(input.Enabled ? null : SchedulePause.Manual),
        Json(ScheduleJson.ToJson(w => ScheduleJson.WriteSource(w, input.Source))), Text(input.Format),
        Json(ScheduleJson.ToJson(w => ScheduleJson.WriteRecurrence(w, input.Recurrence))), Json(RecipientsJson(input.Recipients)),
        Bool(input.Email), Time(input.Enabled ? nextRun : null),
    ];

    public static string RecipientsJson(IReadOnlyList<Guid> recipients) =>
        "[" + string.Join(",", recipients.Select(r => "\"" + r.ToString("D") + "\"")) + "]";

    public static StoredSchedule Read(NpgsqlDataReader r)
    {
        var recipients = new List<Guid>();
        using (var doc = JsonDocument.Parse(r.GetString(11)))
            foreach (var e in doc.RootElement.EnumerateArray())
                if (e.TryGetGuid(out var g)) recipients.Add(g);
        return new StoredSchedule
        {
            TenantId = r.GetGuid(0),
            Id = r.GetGuid(1),
            OwnerId = r.GetGuid(2),
            OwnerName = r.GetString(3),
            Kind = (ScheduleKind)r.GetInt16(4),
            Name = r.GetString(5),
            Enabled = r.GetBoolean(6),
            PausedReason = r.IsDBNull(7) ? null : r.GetString(7),
            Source = ScheduleJson.ParseSource(r.GetString(8)),
            Format = r.GetString(9),
            Recurrence = ScheduleJson.ParseRecurrence(r.GetString(10)),
            Recipients = recipients,
            Email = r.GetBoolean(12),
            StateJson = r.GetString(13),
            NextRunAt = r.IsDBNull(14) ? null : r.GetFieldValue<DateTimeOffset>(14),
            LastRunAt = r.IsDBNull(15) ? null : r.GetFieldValue<DateTimeOffset>(15),
            LastStatus = r.IsDBNull(16) ? null : (ScheduleRunStatus)r.GetInt16(16),
            LastMessage = r.IsDBNull(17) ? null : r.GetString(17),
            Failures = r.GetInt32(18),
            Version = r.GetInt64(19),
            CreatedAt = r.GetFieldValue<DateTimeOffset>(20),
            UpdatedAt = r.GetFieldValue<DateTimeOffset>(21),
        };
    }

    /// <summary>Audit changes <c>[{"m","o","n"}]</c> of name, kind, source, recurrence, format, recipients, e-mail and enabled.</summary>
    private static string Changes(StoredSchedule? before, ScheduleInput? after)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>(512);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartArray();
            Change(w, "name", before?.Name, after?.Name);
            Change(w, "kind", before?.Kind.ToString(), after?.Kind.ToString());
            Change(w, "source", before is null ? null : ScheduleJson.ToJson(x => ScheduleJson.WriteSource(x, before.Source)),
                after is null ? null : ScheduleJson.ToJson(x => ScheduleJson.WriteSource(x, after.Source)));
            Change(w, "recurrence", before is null ? null : ScheduleJson.ToJson(x => ScheduleJson.WriteRecurrence(x, before.Recurrence)),
                after is null ? null : ScheduleJson.ToJson(x => ScheduleJson.WriteRecurrence(x, after.Recurrence)));
            Change(w, "format", before?.Format, after?.Format);
            Change(w, "recipients", before is null ? null : RecipientsJson(before.Recipients), after is null ? null : RecipientsJson(after.Recipients));
            Change(w, "email", before?.Email.ToString(), after?.Email.ToString());
            Change(w, "enabled", before?.Enabled.ToString(), after?.Enabled.ToString());
            w.WriteEndArray();
        }
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void Change(Utf8JsonWriter w, string member, string? before, string? after)
    {
        if (string.Equals(before, after, StringComparison.Ordinal) && member != "name") return;
        w.WriteStartObject();
        w.WriteString("m", member);
        if (before is null) w.WriteNull("o"); else w.WriteString("o", before);
        if (after is null) w.WriteNull("n"); else w.WriteString("n", after);
        w.WriteEndObject();
    }

    private async Task<List<StoredSchedule>> ReadAsync(CriteriaContext ctx, bool all, string sql, NpgsqlParameter[] parameters, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(dataSource.ContextCommand(ctx));
        if (all) batch.BatchCommands.Add(new NpgsqlBatchCommand(OwnerScope));
        var command = new NpgsqlBatchCommand(sql);
        command.Parameters.Add(Uuid(ctx.TenantId));
        command.Parameters.Add(Uuid(ctx.UserId));
        foreach (var p in parameters) command.Parameters.Add(p);
        batch.BatchCommands.Add(command);
        var rows = new List<StoredSchedule>();
        await using var reader = await batch.ExecuteReaderAsync(ct);
        await reader.NextResultAsync(ct);
        if (all) await reader.NextResultAsync(ct);
        while (await reader.ReadAsync(ct)) rows.Add(Read(reader));
        return rows;
    }

    private static string Clip(string value, int max) => value.Length <= max ? value : value[..max];

    internal static NpgsqlBatchCommand Command(string sql, Guid tenant, params NpgsqlParameter[] parameters)
    {
        var command = new NpgsqlBatchCommand(sql);
        command.Parameters.Add(Uuid(tenant));
        foreach (var p in parameters) command.Parameters.Add(p);
        return command;
    }

    internal static NpgsqlParameter Uuid(Guid value) => new NpgsqlParameter<Guid> { TypedValue = value, NpgsqlDbType = NpgsqlDbType.Uuid };
    internal static NpgsqlParameter Text(string value) => new NpgsqlParameter<string> { TypedValue = value, NpgsqlDbType = NpgsqlDbType.Text };
    internal static NpgsqlParameter NullableText(string? value) =>
        value is null ? new NpgsqlParameter { Value = DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text } : Text(value);
    internal static NpgsqlParameter Bool(bool value) => new NpgsqlParameter<bool> { TypedValue = value, NpgsqlDbType = NpgsqlDbType.Boolean };
    internal static NpgsqlParameter Json(string value) => new NpgsqlParameter<string> { TypedValue = value, NpgsqlDbType = NpgsqlDbType.Jsonb };
    internal static NpgsqlParameter Time(DateTimeOffset? value) => value is { } v
        ? new NpgsqlParameter<DateTimeOffset> { TypedValue = v.ToUniversalTime(), NpgsqlDbType = NpgsqlDbType.TimestampTz }
        : new NpgsqlParameter { Value = DBNull.Value, NpgsqlDbType = NpgsqlDbType.TimestampTz };
}
