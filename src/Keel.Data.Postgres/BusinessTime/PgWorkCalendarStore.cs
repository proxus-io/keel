using System.Buffers;
using System.Text.Json;
using Keel.Metadata;
using Keel.Runtime;
using Keel.Runtime.Audit;
using Keel.Runtime.BusinessTime;
using Keel.Runtime.Query;
using Keel.Runtime.Time;
using Npgsql;
using NpgsqlTypes;

namespace Keel.Data.Postgres.BusinessTime;

/// <summary>A stored work calendar: the parsed calendar and its row.</summary>
public sealed record StoredWorkCalendar(Guid Id, string Name, string Caption, WorkCalendar Calendar, long Version, DateTimeOffset UpdatedAt);

/// <summary>
/// Data access for <c>keel.work_calendar</c> (<see cref="Ddl.PgWorkCalendarTables"/>) and the per-request <see cref="BusinessTimeSnapshot"/>.
/// Reads use their own connection with the tenant context (RLS). Writes run in a <see cref="KeelSession"/> transaction, lock the row,
/// check the expected version (409) and record a <c>Keel.WorkCalendar</c> audit row with the commit; the caller commits. A table that
/// is not migrated yet reads as empty.
/// </summary>
public sealed class PgWorkCalendarStore(KeelPostgresDataSource dataSource)
{
    public const string AuditEntity = "Keel.WorkCalendar";
    private const string Table = "keel.work_calendar";
    private const string Columns = "id, name, caption, definition::text, version, updated_at";

    /// <summary>The tenant's calendars by name (at most <paramref name="max"/>).</summary>
    public Task<List<StoredWorkCalendar>> ListAsync(CriteriaContext ctx, int max = 200, CancellationToken ct = default) =>
        ReadAsync(ctx, $"SELECT {Columns} FROM {Table} WHERE tenant_id = $1 ORDER BY name LIMIT {max}", [], Read, ct);

    /// <summary>The calendar named <paramref name="name"/>, or null.</summary>
    public async Task<StoredWorkCalendar?> FindAsync(CriteriaContext ctx, string name, CancellationToken ct = default) =>
        (await ReadAsync(ctx, $"SELECT {Columns} FROM {Table} WHERE tenant_id = $1 AND name = $2", [Text(name)], Read, ct)).FirstOrDefault();

    /// <summary>
    /// The tenant's business-time snapshot: the distinct values of every <c>[TimeZone]</c> member of the model (normalized; unresolvable
    /// values dropped; at most <see cref="BusinessTimeSnapshot.MaxZones"/>), the calendars (at most
    /// <see cref="BusinessTimeSnapshot.MaxCalendars"/>). Two statements.
    /// </summary>
    public async Task<BusinessTimeSnapshot> SnapshotAsync(CriteriaContext ctx, ModelRegistry registry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(registry);
        var sources = new List<string>();
        foreach (var e in registry.Entities)
            if (e.Kind == EntityKind.Entity)
                foreach (var m in e.Members)
                    if (m.TimeZone)
                        sources.Add($"SELECT \"{m.Column}\"::text COLLATE \"C\" AS z FROM \"{e.Schema}\".\"{e.Table}\" WHERE tenant_id = $1 AND \"{m.Column}\" IS NOT NULL");
        var zones = new SortedSet<string>(StringComparer.Ordinal);
        if (sources.Count > 0)
        {
            var sql = "SELECT DISTINCT z FROM (" + string.Join(" UNION ALL ", sources) + ") AS zones LIMIT " + (BusinessTimeSnapshot.MaxZones * 2);
            foreach (var z in await ReadAsync(ctx, sql, [], static r => r.GetString(0), ct))
                if (zones.Count < BusinessTimeSnapshot.MaxZones && KeelTimeZones.Normalize(z) is { } iana && iana == z) zones.Add(z);
        }
        var calendars = new Dictionary<string, WorkCalendar>(StringComparer.Ordinal);
        foreach (var c in await ListAsync(ctx, BusinessTimeSnapshot.MaxCalendars, ct)) calendars[c.Name] = c.Calendar;
        return new BusinessTimeSnapshot([.. zones], calendars);
    }

    /// <summary>Creates a calendar (a duplicate name ⇒ 409). Audited. Returns id and version.</summary>
    public static async Task<(Guid Id, long Version)> CreateAsync(KeelSession session, string name, string caption, string definition,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        List<(Guid, long)> rows;
        try
        {
            rows = await session.RunFrameworkAsync(Command($"""
                INSERT INTO {Table} (tenant_id, name, caption, definition, updated_by) VALUES ($1, $2, $3, $4, $5) RETURNING id, version
                """, session.User.TenantId, Text(name), Text(caption), Json(definition), Uuid(session.User.UserId)),
                static r => (r.GetGuid(0), r.GetInt64(1)), ct);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new KeelConflictException("A work calendar with this name already exists.");
        }
        session.RecordFrameworkAudit(AuditEntity, rows[0].Item1, AuditOp.Create, Changes(null, null, name, caption, definition));
        return rows[0];
    }

    /// <summary>Replaces caption and definition (the name never changes); 404 when missing, 409 on a version mismatch. Returns the version.</summary>
    public static async Task<long> UpdateAsync(KeelSession session, Guid id, string caption, string definition, long? expectedVersion,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var (name, oldCaption, oldDefinition) = await LockAsync(session, id, expectedVersion, ct);
        var version = (await session.RunFrameworkAsync(Command($"""
            UPDATE {Table} SET caption = $3, definition = $4, version = version + 1, updated_at = now(), updated_by = $5
            WHERE tenant_id = $1 AND id = $2 RETURNING version
            """, session.User.TenantId, Uuid(id), Text(caption), Json(definition), Uuid(session.User.UserId)), static r => r.GetInt64(0), ct))[0];
        session.RecordFrameworkAudit(AuditEntity, id, AuditOp.Update, Changes(oldCaption, oldDefinition, name, caption, definition));
        return version;
    }

    /// <summary>Deletes a calendar (404 / 409 like <see cref="UpdateAsync"/>). Objects naming it fall back to the default calendar.</summary>
    public static async Task DeleteAsync(KeelSession session, Guid id, long? expectedVersion, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var (name, caption, definition) = await LockAsync(session, id, expectedVersion, ct);
        await session.RunFrameworkAsync(Command($"DELETE FROM {Table} WHERE tenant_id = $1 AND id = $2 RETURNING id", session.User.TenantId, Uuid(id)),
            static r => r.GetGuid(0), ct);
        session.RecordFrameworkAudit(AuditEntity, id, AuditOp.Delete, Changes(caption, definition, name, null, null));
    }

    private static async Task<(string Name, string Caption, string Definition)> LockAsync(KeelSession session, Guid id, long? expected,
        CancellationToken ct)
    {
        var rows = await session.RunFrameworkAsync(Command($"SELECT name, caption, definition::text, version FROM {Table} WHERE tenant_id = $1 AND id = $2 FOR UPDATE",
            session.User.TenantId, Uuid(id)), static r => (r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt64(3)), ct);
        if (rows.Count == 0) throw new KeelNotFoundException();
        if (expected is { } e && e != rows[0].Item4) throw new KeelConcurrencyException();
        return (rows[0].Item1, rows[0].Item2, rows[0].Item3);
    }

    private static StoredWorkCalendar Read(NpgsqlDataReader r)
    {
        var name = r.GetString(1);
        WorkCalendar calendar;
        try
        {
            calendar = WorkCalendarJson.Parse(name, r.GetString(3));
        }
        catch (KeelQueryException)
        {
            calendar = WorkCalendar.None with { Name = name }; // a row written by an older version: readable, no shifts
        }
        return new StoredWorkCalendar(r.GetGuid(0), name, r.GetString(2), calendar, r.GetInt64(4), r.GetFieldValue<DateTimeOffset>(5));
    }

    /// <summary>Audit changes <c>[{"m","o","n"}]</c> of name, caption and definition.</summary>
    private static string Changes(string? oldCaption, string? oldDefinition, string name, string? caption, string? definition)
    {
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartArray();
            Change(w, "name", oldCaption is null ? null : name, caption is null ? null : name, always: true);
            Change(w, "caption", oldCaption, caption, always: false);
            Change(w, "definition", oldDefinition, definition, always: false);
            w.WriteEndArray();
        }
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void Change(Utf8JsonWriter w, string member, string? before, string? after, bool always)
    {
        if (!always && string.Equals(before, after, StringComparison.Ordinal)) return;
        w.WriteStartObject();
        w.WriteString("m", member);
        if (before is null) w.WriteNull("o"); else w.WriteString("o", before);
        if (after is null) w.WriteNull("n"); else w.WriteString("n", after);
        w.WriteEndObject();
    }

    private async Task<List<T>> ReadAsync<T>(CriteriaContext ctx, string sql, NpgsqlParameter[] parameters, Func<NpgsqlDataReader, T> read,
        CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(dataSource.ContextCommand(ctx));
        var command = new NpgsqlBatchCommand(sql);
        command.Parameters.Add(Uuid(ctx.TenantId));
        foreach (var p in parameters) command.Parameters.Add(p);
        batch.BatchCommands.Add(command);
        var rows = new List<T>();
        try
        {
            await using var reader = await batch.ExecuteReaderAsync(ct);
            await reader.NextResultAsync(ct);
            while (await reader.ReadAsync(ct)) rows.Add(read(reader));
        }
        catch (PostgresException ex) when (ex.SqlState is PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.UndefinedColumn)
        {
            // Not migrated yet: no calendars / zones.
        }
        return rows;
    }

    private static NpgsqlBatchCommand Command(string sql, Guid tenant, params NpgsqlParameter[] parameters)
    {
        var command = new NpgsqlBatchCommand(sql);
        command.Parameters.Add(Uuid(tenant));
        foreach (var p in parameters) command.Parameters.Add(p);
        return command;
    }

    private static NpgsqlParameter Uuid(Guid value) => new NpgsqlParameter<Guid> { TypedValue = value, NpgsqlDbType = NpgsqlDbType.Uuid };
    private static NpgsqlParameter Text(string value) => new NpgsqlParameter<string> { TypedValue = value, NpgsqlDbType = NpgsqlDbType.Text };
    private static NpgsqlParameter Json(string value) => new NpgsqlParameter<string> { TypedValue = value, NpgsqlDbType = NpgsqlDbType.Jsonb };
}
