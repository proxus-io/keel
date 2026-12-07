using System.Buffers;
using System.Text.Json;
using Keel.Runtime;
using Keel.Runtime.Audit;
using Keel.Runtime.Query;
using Npgsql;
using NpgsqlTypes;

namespace Keel.Data.Postgres.Dashboards;

/// <summary>Who reads: the RLS context of <c>keel.dashboard</c> (role names for role-scoped rows; organization-settings editors see every shared row).</summary>
public sealed record DashboardReader(CriteriaContext Context, IReadOnlyList<string> Roles, bool Admin);

/// <summary>A stored dashboard (the document only when read singly).</summary>
public sealed record DashboardRow(Guid Id, Guid OwnerId, string OwnerName, short Scope, IReadOnlyList<string> ViewRoles, IReadOnlyList<string> EditRoles,
    string Title, string Folder, IReadOnlyList<string> Tags, string? ContextEntity, string? DocJson, long Version, DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt, string UpdatedByName)
{
    /// <summary>The document's <c>title</c> (a JSON string or object of language → text).</summary>
    public string? TitleJson { get; init; }
}

/// <summary>What a create / update writes (validated by the caller).</summary>
public sealed record DashboardWrite(short Scope, IReadOnlyList<string> ViewRoles, IReadOnlyList<string> EditRoles, string Title, string Folder,
    IReadOnlyList<string> Tags, string? ContextEntity, string DocJson, string? Message);

/// <summary>One entry of a dashboard's history.</summary>
public sealed record DashboardVersionRow(long Version, DateTimeOffset CreatedAt, string CreatedByName, string? Message, string? DocJson);

/// <summary>
/// Data access for <c>keel.dashboard</c> / <c>keel.dashboard_version</c> (<see cref="Ddl.PgDashboardTables"/>). Every statement runs after the
/// tenant / user context and the dashboard context (<c>app.roles</c>, <c>app.dashboard_admin</c>), so the RESTRICTIVE owner policy decides what
/// exists for the caller: another user's personal dashboard is "not found" exactly like a missing one. Writes run in a <see cref="KeelSession"/>
/// transaction (read-only under view-as), lock the row, check the expected version (409), append a version (the last
/// <see cref="KeptVersions"/> are kept) and record a <c>Keel.Dashboard</c> audit row with the commit. The caller commits.
/// </summary>
public sealed class PgDashboardStore(KeelPostgresDataSource dataSource)
{
    public const string AuditEntity = "Keel.Dashboard";
    public const int KeptVersions = 100;
    private const string Table = "keel.dashboard";
    private const string Versions = "keel.dashboard_version";
    /// <summary>Arrays travel as text joined with the unit separator (the slim data source has no array types); tags and roles never contain it.</summary>
    private const char Separator = '\u001f';
    private const string Columns = "id, owner_id, owner_name, scope, array_to_string(view_roles, chr(31)), array_to_string(edit_roles, chr(31)), title, folder, " +
        "array_to_string(tags, chr(31)), context_entity, {0}, version, created_at, updated_at, updated_by_name, (doc->'title')::text";

    public Task<List<DashboardRow>> ListAsync(DashboardReader reader, CancellationToken ct = default) =>
        ReadAsync(reader, string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "SELECT " + Columns + " FROM " + Table + " WHERE tenant_id = $1 ORDER BY folder, title, id", "NULL::text"), [], Read, ct);

    public async Task<DashboardRow?> GetAsync(DashboardReader reader, Guid id, CancellationToken ct = default) =>
        (await ReadAsync(reader, string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "SELECT " + Columns + " FROM " + Table + " WHERE tenant_id = $1 AND id = $2", "doc::text"), [Uuid(id)], Read, ct)).FirstOrDefault();

    /// <summary>The caller's personal dashboards, or (<paramref name="shared"/>) every shared dashboard of the tenant.</summary>
    public async Task<long> CountAsync(DashboardReader reader, bool shared, CancellationToken ct = default) =>
        (await ReadAsync(reader with { Admin = true }, shared
            ? "SELECT count(*) FROM " + Table + " WHERE tenant_id = $1 AND scope <> 1"
            : "SELECT count(*) FROM " + Table + " WHERE tenant_id = $1 AND scope = 1 AND owner_id = $2", shared ? [] : [Uuid(reader.Context.UserId)],
            static r => r.GetInt64(0), ct)).FirstOrDefault();

    /// <summary>The history of a visible dashboard, newest first (empty when it is not visible).</summary>
    public Task<List<DashboardVersionRow>> VersionsAsync(DashboardReader reader, Guid id, CancellationToken ct = default) =>
        ReadAsync(reader, "SELECT version, created_at, created_by_name, message, NULL::text FROM " + Versions +
            " WHERE tenant_id = $1 AND dashboard_id = $2 ORDER BY version DESC", [Uuid(id)], ReadVersion, ct);

    public async Task<DashboardVersionRow?> VersionAsync(DashboardReader reader, Guid id, long version, CancellationToken ct = default) =>
        (await ReadAsync(reader, "SELECT version, created_at, created_by_name, message, doc::text FROM " + Versions +
            " WHERE tenant_id = $1 AND dashboard_id = $2 AND version = $3", [Uuid(id), Long(version)], ReadVersion, ct)).FirstOrDefault();

    /// <summary>
    /// Creates a dashboard owned by the session's user (version 1 also in the history). Audited as a create. <paramref name="id"/>: a fixed
    /// id (seeds and imports; a duplicate fails on the primary key), else a new UUIDv7.
    /// </summary>
    public static async Task<(Guid Id, long Version)> CreateAsync(KeelSession session, DashboardWrite write, bool admin, CancellationToken ct = default,
        Guid? id = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(write);
        var user = session.User;
        await SetContextAsync(session, admin, ct);
        var name = Clip(user.UserName, 200);
        var created = (await session.RunFrameworkAsync(Command($"""
            INSERT INTO {Table} (tenant_id, id, owner_id, owner_name, scope, view_roles, edit_roles, title, folder, tags, context_entity, doc, updated_by, updated_by_name)
            VALUES ($1, COALESCE($12, uuidv7()), $2, $3, $4, string_to_array($5, chr(31)), string_to_array($6, chr(31)), $7, $8, string_to_array($9, chr(31)), $10, $11, $2, $3)
            RETURNING id
            """, user.TenantId, Uuid(user.UserId), Text(name), Small(write.Scope), Text(Join(write.ViewRoles)), Text(Join(write.EditRoles)),
            Text(write.Title), Text(write.Folder), Text(Join(write.Tags)), NullableText(write.ContextEntity), Json(write.DocJson), NullableUuid(id)),
            static r => r.GetGuid(0), ct))[0];
        await AppendVersionAsync(session, created, 1, user.UserId, write, ct);
        session.RecordFrameworkAudit(AuditEntity, created, AuditOp.Create, Changes(null, write, 1));
        return (created, 1);
    }

    /// <summary>
    /// Replaces the document and sharing of the visible dashboard <paramref name="id"/>; missing / invisible ⇒ 404, a stale
    /// <paramref name="expectedVersion"/> ⇒ 409. Appends the new version and prunes the history. Returns the new version.
    /// </summary>
    public static async Task<long> UpdateAsync(KeelSession session, Guid id, DashboardWrite write, long? expectedVersion, bool admin, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(write);
        var current = await LockAsync(session, id, expectedVersion, admin, ct);
        var user = session.User;
        var name = Clip(user.UserName, 200);
        var version = (await session.RunFrameworkAsync(Command($"""
            UPDATE {Table} SET scope = $3, view_roles = string_to_array($4, chr(31)), edit_roles = string_to_array($5, chr(31)), title = $6, folder = $7,
                tags = string_to_array($8, chr(31)), context_entity = $9, doc = $10, version = version + 1, updated_at = now(), updated_by = $11, updated_by_name = $12
            WHERE tenant_id = $1 AND id = $2 RETURNING version
            """, user.TenantId, Uuid(id), Small(write.Scope), Text(Join(write.ViewRoles)), Text(Join(write.EditRoles)), Text(write.Title),
            Text(write.Folder), Text(Join(write.Tags)), NullableText(write.ContextEntity), Json(write.DocJson), Uuid(user.UserId), Text(name)),
            static r => r.GetInt64(0), ct))[0];
        await AppendVersionAsync(session, id, version, current.OwnerId, write, ct);
        await session.RunFrameworkAsync(Command($"DELETE FROM {Versions} WHERE tenant_id = $1 AND dashboard_id = $2 AND version <= $3 RETURNING version",
            user.TenantId, Uuid(id), Long(version - KeptVersions)), static r => r.GetInt64(0), ct);
        session.RecordFrameworkAudit(AuditEntity, id, AuditOp.Update, Changes(current, write, version));
        return version;
    }

    /// <summary>Deletes the visible dashboard (and its history). 404 / 409 like <see cref="UpdateAsync"/>. Audited as a delete.</summary>
    public static async Task DeleteAsync(KeelSession session, Guid id, long? expectedVersion, bool admin, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var current = await LockAsync(session, id, expectedVersion, admin, ct);
        await session.RunFrameworkAsync(Command($"DELETE FROM {Table} WHERE tenant_id = $1 AND id = $2 RETURNING id", session.User.TenantId, Uuid(id)),
            static r => r.GetGuid(0), ct);
        session.RecordFrameworkAudit(AuditEntity, id, AuditOp.Delete, Changes(current, null, current.Version));
    }

    /// <summary>The visible row, locked for the transaction; 404 when missing or not visible, 409 on a version mismatch.</summary>
    public static async Task<DashboardRow> LockAsync(KeelSession session, Guid id, long? expectedVersion, bool admin, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(session);
        await SetContextAsync(session, admin, ct);
        var rows = await session.RunFrameworkAsync(Command(string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "SELECT " + Columns + " FROM " + Table + " WHERE tenant_id = $1 AND id = $2 FOR UPDATE", "doc::text"), session.User.TenantId, Uuid(id)), Read, ct);
        if (rows.Count == 0) throw new KeelNotFoundException();
        if (expectedVersion is { } e && e != rows[0].Version) throw new KeelConcurrencyException();
        return rows[0];
    }

    private static async Task AppendVersionAsync(KeelSession session, Guid id, long version, Guid owner, DashboardWrite write, CancellationToken ct) =>
        await session.RunFrameworkAsync(Command($"""
            INSERT INTO {Versions} (tenant_id, dashboard_id, version, owner_id, doc, message, created_by, created_by_name)
            VALUES ($1, $2, $3, $4, $5, $6, $7, $8) RETURNING version
            """, session.User.TenantId, Uuid(id), Long(version), Uuid(owner), Json(write.DocJson), NullableText(write.Message), Uuid(session.User.UserId),
            Text(Clip(session.User.UserName, 200))), static r => r.GetInt64(0), ct);

    private static async Task SetContextAsync(KeelSession session, bool admin, CancellationToken ct) =>
        await session.RunFrameworkAsync(ContextCommand(session.User.Roles, admin), static r => r.GetString(0), ct);

    /// <summary>The dashboard RLS context: the caller's role names and the organization-settings flag (transaction-local).</summary>
    public static NpgsqlBatchCommand ContextCommand(IReadOnlyList<string> roles, bool admin)
    {
        ArgumentNullException.ThrowIfNull(roles);
        var command = new NpgsqlBatchCommand("SELECT set_config('app.roles', $1, true), set_config('app.dashboard_admin', $2, true)");
        command.Parameters.Add(Text(string.Join(',', roles.Where(r => r.Length > 0 && !r.Contains(',', StringComparison.Ordinal) && !r.Any(char.IsControl)))));
        command.Parameters.Add(Text(admin ? "on" : ""));
        return command;
    }

    private static DashboardRow Read(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetInt16(3), Split(r, 4), Split(r, 5), r.GetString(6), r.GetString(7), Split(r, 8),
        r.IsDBNull(9) ? null : r.GetString(9), r.IsDBNull(10) ? null : r.GetString(10), r.GetInt64(11), r.GetFieldValue<DateTimeOffset>(12),
        r.GetFieldValue<DateTimeOffset>(13), r.GetString(14)) { TitleJson = r.IsDBNull(15) ? null : r.GetString(15) };

    private static DashboardVersionRow ReadVersion(NpgsqlDataReader r) =>
        new(r.GetInt64(0), r.GetFieldValue<DateTimeOffset>(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4));

    private static string[] Split(NpgsqlDataReader r, int ordinal) =>
        r.IsDBNull(ordinal) || r.GetString(ordinal) is not { Length: > 0 } s ? [] : s.Split(Separator);

    private static string Join(IReadOnlyList<string> values) => string.Join(Separator, values);

    /// <summary>Audit changes <c>[{"m","o","n"}]</c> of title, folder, scope, roles and version.</summary>
    private static string Changes(DashboardRow? before, DashboardWrite? after, long version)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartArray();
            Change(w, "title", before?.Title, after?.Title, before is null || after is null);
            Change(w, "folder", before?.Folder, after?.Folder, false);
            Change(w, "scope", before?.Scope.ToString(System.Globalization.CultureInfo.InvariantCulture),
                after?.Scope.ToString(System.Globalization.CultureInfo.InvariantCulture), false);
            Change(w, "viewRoles", before is null ? null : string.Join(',', before.ViewRoles), after is null ? null : string.Join(',', after.ViewRoles), false);
            Change(w, "editRoles", before is null ? null : string.Join(',', before.EditRoles), after is null ? null : string.Join(',', after.EditRoles), false);
            Change(w, "version", before?.Version.ToString(System.Globalization.CultureInfo.InvariantCulture),
                after is null ? null : version.ToString(System.Globalization.CultureInfo.InvariantCulture), true);
            if (after?.Message is { } message) Change(w, "message", null, message, true);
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

    private static string Clip(string value, int max) => value.Length <= max ? value : value[..max];

    /// <summary>Runs <c>[tenant command, dashboard context, sql]</c>; <c>$1</c> = tenant, then <paramref name="parameters"/>.</summary>
    private async Task<List<T>> ReadAsync<T>(DashboardReader reader, string sql, NpgsqlParameter[] parameters, Func<NpgsqlDataReader, T> read,
        CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using var batch = new NpgsqlBatch(connection, transaction);
        batch.BatchCommands.Add(dataSource.ContextCommand(reader.Context));
        batch.BatchCommands.Add(ContextCommand(reader.Roles, reader.Admin));
        var command = new NpgsqlBatchCommand(sql);
        command.Parameters.Add(Uuid(reader.Context.TenantId));
        foreach (var p in parameters) command.Parameters.Add(p);
        batch.BatchCommands.Add(command);
        var rows = new List<T>();
        try
        {
            await using (var r = await batch.ExecuteReaderAsync(ct))
            {
                await r.NextResultAsync(ct);
                await r.NextResultAsync(ct);
                while (await r.ReadAsync(ct)) rows.Add(read(r));
            }
            await transaction.CommitAsync(ct);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UndefinedTable)
        {
            // Not migrated yet (keel migrate diff adds keel.dashboard): no runtime dashboards, code dashboards still work.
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
    private static NpgsqlParameter NullableText(string? value) =>
        value is null ? new NpgsqlParameter { Value = DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text } : Text(value);
    private static NpgsqlParameter NullableUuid(Guid? value) =>
        value is { } v ? Uuid(v) : new NpgsqlParameter { Value = DBNull.Value, NpgsqlDbType = NpgsqlDbType.Uuid };
    private static NpgsqlParameter Small(short value) => new NpgsqlParameter<short> { TypedValue = value, NpgsqlDbType = NpgsqlDbType.Smallint };
    private static NpgsqlParameter Long(long value) => new NpgsqlParameter<long> { TypedValue = value, NpgsqlDbType = NpgsqlDbType.Bigint };
    private static NpgsqlParameter Json(string value) => new NpgsqlParameter<string> { TypedValue = value, NpgsqlDbType = NpgsqlDbType.Jsonb };
}
