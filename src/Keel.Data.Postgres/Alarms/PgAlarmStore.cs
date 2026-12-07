using System.Globalization;
using Keel.Runtime;
using Keel.Runtime.Alarms;
using Keel.Runtime.Query;
using Npgsql;
using NpgsqlTypes;
using static Keel.Data.Postgres.Users.PgUserDirectory;

namespace Keel.Data.Postgres.Alarms;

/// <summary>Filters of an alarm listing (all optional; <see cref="RuleIds"/> is the caller's visible rules, never empty).</summary>
public sealed record AlarmQuery
{
    public required IReadOnlyCollection<string> RuleIds { get; init; }
    public IReadOnlyCollection<AlarmState>? States { get; init; }
    public IReadOnlyCollection<AlarmSeverity>? Severities { get; init; }
    public string? ScopeEntityId { get; init; }
    public Guid? ScopeId { get; init; }
    /// <summary>null = both, true = shelved only, false = not shelved (at <see cref="Now"/>).</summary>
    public bool? Shelved { get; init; }
    public DateTimeOffset Now { get; init; }
    /// <summary>Keyset: rows after (last_raised_at, id) in the descending order.</summary>
    public (DateTimeOffset At, Guid Id)? After { get; init; }
    public int Take { get; init; } = 50;
}

/// <summary>The open alarm facts the summary (bell badge) needs.</summary>
public sealed record AlarmOpenRow(Guid Id, string RuleId, Guid ScopeId, AlarmSeverity Severity, AlarmState State, DateTimeOffset LastRaisedAt,
    DateTimeOffset? ShelvedUntil);

/// <summary>
/// Reads of <c>keel.alarm</c>, <c>keel.alarm_event</c> and <c>keel.alarm_seen</c> (own connection, tenant context + explicit tenant
/// predicate). Visibility of single alarms is decided by the caller (<see cref="AlarmSecurity"/> plus the scope object's read check);
/// listings are restricted to the caller's visible rules here. Writes are in <c>PgAlarmStore.Commands</c> / <c>PgAlarmStore.Engine</c>.
/// </summary>
public sealed partial class PgAlarmStore(KeelPostgresDataSource dataSource)
{
    /// <summary>Entity id of the alarm audit rows (object id = alarm id).</summary>
    public const string AuditEntity = "Keel.Alarm";
    public const int MaxTake = 200, MaxEvents = 500;
    private const string Alarms = "keel.alarm", Events = "keel.alarm_event", States = "keel.alarm_rule_state", Seen = "keel.alarm_seen";
    private const string Columns = "id, rule_id, scope_entity_id, scope_id, severity, state, raised_at, last_raised_at, cleared_at, acked_at, " +
        "acked_by, closed_at, shelved_until, occurrences, value, scope_name, message_values::text, version";

    /// <summary>A page of alarms (most recently raised first) matching <paramref name="q"/>.</summary>
    public async Task<List<AlarmInstance>> ListAsync(CriteriaContext ctx, AlarmQuery q, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(q);
        if (q.RuleIds.Count == 0) return [];
        var where = new List<string> { "tenant_id = $1", "rule_id IN (SELECT jsonb_array_elements_text($2))" };
        var parameters = new List<NpgsqlParameter> { TextArray(q.RuleIds) };
        string P(NpgsqlParameter p)
        {
            parameters.Add(p);
            return "$" + (parameters.Count + 1).ToString(CultureInfo.InvariantCulture);
        }
        if (q.States is { Count: > 0 } states) where.Add($"state IN (SELECT jsonb_array_elements_text({P(NumberArray(states.Select(s => (int)s)))})::smallint)");
        if (q.Severities is { Count: > 0 } severities) where.Add($"severity IN (SELECT jsonb_array_elements_text({P(NumberArray(severities.Select(s => (int)s)))})::smallint)");
        if (q.ScopeEntityId is { } scopeEntity) where.Add($"scope_entity_id = {P(Text(scopeEntity))}");
        if (q.ScopeId is { } scopeId) where.Add($"scope_id = {P(Uuid(scopeId))}");
        if (q.Shelved is { } shelved)
        {
            var now = P(Time(q.Now));
            where.Add(shelved ? $"shelved_until > {now}" : $"(shelved_until IS NULL OR shelved_until <= {now})");
        }
        if (q.After is { } after) where.Add($"(last_raised_at, id) < ({P(Time(after.At))}, {P(Uuid(after.Id))})");
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(dataSource.ContextCommand(ctx));
        batch.BatchCommands.Add(Command($"""
            SELECT {Columns} FROM {Alarms} WHERE {string.Join(" AND ", where)}
            ORDER BY last_raised_at DESC, id DESC LIMIT {Math.Clamp(q.Take, 1, MaxTake + 1)}
            """, ctx.TenantId, [.. parameters]));
        await using var reader = await batch.ExecuteReaderAsync(ct);
        await reader.NextResultAsync(ct);
        var items = new List<AlarmInstance>();
        while (await reader.ReadAsync(ct)) items.Add(Read(reader));
        return items;
    }

    /// <summary>Every open alarm of the visible rules (at most <paramref name="limit"/>, most recent first) for the summary.</summary>
    public async Task<List<AlarmOpenRow>> OpenAsync(CriteriaContext ctx, IReadOnlyCollection<string> ruleIds, int limit, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(ruleIds);
        if (ruleIds.Count == 0) return [];
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(dataSource.ContextCommand(ctx));
        batch.BatchCommands.Add(Command($"""
            SELECT id, rule_id, scope_id, severity, state, last_raised_at, shelved_until FROM {Alarms}
            WHERE tenant_id = $1 AND rule_id IN (SELECT jsonb_array_elements_text($2)) AND state < 3
            ORDER BY last_raised_at DESC, id DESC LIMIT {Math.Max(1, limit)}
            """, ctx.TenantId, TextArray(ruleIds)));
        await using var reader = await batch.ExecuteReaderAsync(ct);
        await reader.NextResultAsync(ct);
        var rows = new List<AlarmOpenRow>();
        while (await reader.ReadAsync(ct))
            rows.Add(new AlarmOpenRow(reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2), (AlarmSeverity)reader.GetInt16(3),
                (AlarmState)reader.GetInt16(4), reader.GetFieldValue<DateTimeOffset>(5),
                reader.IsDBNull(6) ? null : reader.GetFieldValue<DateTimeOffset>(6)));
        return rows;
    }

    /// <summary>One alarm of the caller's tenant; null for unknown ids and other tenants' alarms alike.</summary>
    public async Task<AlarmInstance?> GetAsync(CriteriaContext ctx, Guid id, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(dataSource.ContextCommand(ctx));
        batch.BatchCommands.Add(Command($"SELECT {Columns} FROM {Alarms} WHERE tenant_id = $1 AND id = $2", ctx.TenantId, Uuid(id)));
        await using var reader = await batch.ExecuteReaderAsync(ct);
        await reader.NextResultAsync(ct);
        return await reader.ReadAsync(ct) ? Read(reader) : null;
    }

    /// <summary>The timeline of an alarm, oldest first (at most <see cref="MaxEvents"/>, the newest kept).</summary>
    public async Task<List<AlarmEventRecord>> EventsAsync(CriteriaContext ctx, Guid alarmId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(dataSource.ContextCommand(ctx));
        batch.BatchCommands.Add(Command($"""
            SELECT * FROM (SELECT id, alarm_id, at, kind, user_id, user_name, comment, value, shelved_until FROM {Events}
            WHERE tenant_id = $1 AND alarm_id = $2 ORDER BY at DESC, id DESC LIMIT {MaxEvents}) e ORDER BY at, id
            """, ctx.TenantId, Uuid(alarmId)));
        await using var reader = await batch.ExecuteReaderAsync(ct);
        await reader.NextResultAsync(ct);
        var events = new List<AlarmEventRecord>();
        while (await reader.ReadAsync(ct))
            events.Add(new AlarmEventRecord(reader.GetGuid(0), reader.GetGuid(1), reader.GetFieldValue<DateTimeOffset>(2),
                (AlarmEventKind)reader.GetInt16(3), reader.IsDBNull(4) ? null : reader.GetGuid(4), reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6), reader.IsDBNull(7) ? null : reader.GetDouble(7),
                reader.IsDBNull(8) ? null : reader.GetFieldValue<DateTimeOffset>(8)));
        return events;
    }

    /// <summary>When the caller last opened the notification center (null = never).</summary>
    public async Task<DateTimeOffset?> SeenAsync(CriteriaContext ctx, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(dataSource.ContextCommand(ctx));
        batch.BatchCommands.Add(Command($"SELECT seen_at FROM {Seen} WHERE tenant_id = $1 AND user_id = $2", ctx.TenantId, Uuid(ctx.UserId)));
        await using var reader = await batch.ExecuteReaderAsync(ct);
        await reader.NextResultAsync(ct);
        return await reader.ReadAsync(ct) ? reader.GetFieldValue<DateTimeOffset>(0) : null;
    }

    /// <summary>Marks everything raised up to <paramref name="at"/> as read for the caller (never moves backwards).</summary>
    public async Task MarkSeenAsync(CriteriaContext ctx, DateTimeOffset at, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using var batch = new NpgsqlBatch(connection, transaction);
        batch.BatchCommands.Add(dataSource.ContextCommand(ctx));
        batch.BatchCommands.Add(Command($"""
            INSERT INTO {Seen} AS s (tenant_id, user_id, seen_at) VALUES ($1, $2, $3)
            ON CONFLICT (tenant_id, user_id) DO UPDATE SET seen_at = GREATEST(s.seen_at, EXCLUDED.seen_at)
            """, ctx.TenantId, Uuid(ctx.UserId), Time(at)));
        await batch.ExecuteNonQueryAsync(ct);
        await transaction.CommitAsync(ct);
    }

    internal static AlarmInstance Read(NpgsqlDataReader r) => new()
    {
        Id = r.GetGuid(0),
        RuleId = r.GetString(1),
        ScopeEntityId = r.GetString(2),
        ScopeId = r.GetGuid(3),
        Severity = (AlarmSeverity)r.GetInt16(4),
        State = (AlarmState)r.GetInt16(5),
        RaisedAt = r.GetFieldValue<DateTimeOffset>(6),
        LastRaisedAt = r.GetFieldValue<DateTimeOffset>(7),
        ClearedAt = r.IsDBNull(8) ? null : r.GetFieldValue<DateTimeOffset>(8),
        AcknowledgedAt = r.IsDBNull(9) ? null : r.GetFieldValue<DateTimeOffset>(9),
        AcknowledgedBy = r.IsDBNull(10) ? null : r.GetGuid(10),
        ClosedAt = r.IsDBNull(11) ? null : r.GetFieldValue<DateTimeOffset>(11),
        ShelvedUntil = r.IsDBNull(12) ? null : r.GetFieldValue<DateTimeOffset>(12),
        Occurrences = r.GetInt32(13),
        Value = r.IsDBNull(14) ? null : r.GetDouble(14),
        ScopeName = r.IsDBNull(15) ? null : r.GetString(15),
        Values = r.IsDBNull(16) ? null : r.GetString(16),
        Version = r.GetInt64(17),
    };

    internal static NpgsqlParameter Time(DateTimeOffset value) =>
        new NpgsqlParameter<DateTimeOffset> { TypedValue = value.ToUniversalTime(), NpgsqlDbType = NpgsqlDbType.TimestampTz };

    internal static NpgsqlParameter NullableTime(DateTimeOffset? value) => value is { } v
        ? Time(v) : new NpgsqlParameter { Value = DBNull.Value, NpgsqlDbType = NpgsqlDbType.TimestampTz };

    internal static NpgsqlParameter Double(double? value) => value is { } v && double.IsFinite(v)
        ? new NpgsqlParameter<double> { TypedValue = v, NpgsqlDbType = NpgsqlDbType.Double }
        : new NpgsqlParameter { Value = DBNull.Value, NpgsqlDbType = NpgsqlDbType.Double };

    internal static NpgsqlParameter Short(int value) => new NpgsqlParameter<short> { TypedValue = (short)value, NpgsqlDbType = NpgsqlDbType.Smallint };

    internal static NpgsqlParameter NullableUuid(Guid? value) => value is { } v
        ? Uuid(v) : new NpgsqlParameter { Value = DBNull.Value, NpgsqlDbType = NpgsqlDbType.Uuid };

    internal static NpgsqlParameter NullableJson(string? value) => value is null
        ? new NpgsqlParameter { Value = DBNull.Value, NpgsqlDbType = NpgsqlDbType.Jsonb } : Json(value);

    internal static NpgsqlParameter TextArray(IEnumerable<string> values) => Json(Runtime.Alarms.AlarmJson.WriteStrings(values));

    private static NpgsqlParameter NumberArray(IEnumerable<int> values) =>
        Json("[" + string.Join(",", values.Select(v => v.ToString(CultureInfo.InvariantCulture))) + "]");
}
