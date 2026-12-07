using System.Buffers;
using System.Text.Json;
using Keel.Metadata;
using Keel.Runtime;
using Keel.Runtime.Audit;
using Keel.Runtime.ObjectSets;
using Keel.Runtime.Query;
using Npgsql;
using NpgsqlTypes;

namespace Keel.Data.Postgres.ObjectSets;

/// <summary>What a create / update writes (validated by the caller): the stored definition JSON is <see cref="ObjectSetJson.DefinitionJson"/>.</summary>
public sealed record ObjectSetWrite(string Name, ObjectSetKind Kind, string EntityId, string Caption, string DefinitionJson);

/// <summary>
/// Data access for <c>keel.object_set</c> (<see cref="Ddl.PgObjectSetTables"/>). Reads use their own connection with the tenant and user
/// context (tenant RLS) and state the visibility explicitly: shared sets of the tenant, or personal sets of the caller — another user's
/// personal set is never read, so it is "not found" exactly like a missing one. Writes run in a <see cref="KeelSession"/> transaction (a
/// read-only view-as session cannot write), lock the row, check the expected version (409) and record a <c>Keel.ObjectSet</c> audit row
/// with the commit. The caller commits.
/// </summary>
public sealed class PgObjectSetStore(KeelPostgresDataSource dataSource)
{
    /// <summary>Entity id of the object-set audit rows.</summary>
    public const string AuditEntity = "Keel.ObjectSet";
    private const string Table = "keel.object_set";
    private const string Columns = "id, name, scope, owner_id, owner_name, entity_id, caption, definition::text, version, created_at, updated_at";
    private const string Visible = "tenant_id = $1 AND (scope = 2 OR owner_id = $2)";

    /// <summary>Every set the caller may see (shared, own personal), optionally of one source entity, by name.</summary>
    public Task<List<ObjectSetDefinition>> ListAsync(CriteriaContext ctx, ModelRegistry registry, CancellationToken ct = default) =>
        ReadAsync(ctx, $"SELECT {Columns} FROM {Table} WHERE {Visible} ORDER BY name, scope", [], r => Read(r, registry), ct);

    /// <summary>The visible sets named <paramref name="names"/> (both kinds; the resolver picks by precedence).</summary>
    public Task<List<ObjectSetDefinition>> FindAsync(CriteriaContext ctx, ModelRegistry registry, IReadOnlyCollection<string> names,
        CancellationToken ct = default) =>
        // Set names never contain a comma (ObjectSetRules.NameError), and the slim data source has no arrays: one text parameter.
        ReadAsync(ctx, $"SELECT {Columns} FROM {Table} WHERE {Visible} AND name = ANY(string_to_array($3, ','))",
            [Text(string.Join(',', names.Where(n => ObjectSetRules.NameError(n) is null)))], r => Read(r, registry), ct);

    /// <summary>The visible set with id <paramref name="id"/>, or null.</summary>
    public async Task<ObjectSetDefinition?> GetAsync(CriteriaContext ctx, ModelRegistry registry, Guid id, CancellationToken ct = default) =>
        (await ReadAsync(ctx, $"SELECT {Columns} FROM {Table} WHERE {Visible} AND id = $3", [Uuid(id)], r => Read(r, registry), ct)).FirstOrDefault();

    /// <summary>The caller's personal sets (<see cref="ObjectSetKind.User"/>) or the tenant's shared sets.</summary>
    public async Task<long> CountAsync(CriteriaContext ctx, ObjectSetKind kind, CancellationToken ct = default) =>
        (await ReadAsync(ctx, kind == ObjectSetKind.Tenant ? $"SELECT count(*) FROM {Table} WHERE tenant_id = $1 AND scope = 2 AND $2::uuid IS NOT NULL"
            : $"SELECT count(*) FROM {Table} WHERE tenant_id = $1 AND scope = 1 AND owner_id = $2", [], static r => r.GetInt64(0), ct))
            .FirstOrDefault();

    /// <summary>Creates a set (a duplicate name in the same scope ⇒ 409). Audited as a create. Returns the id and version.</summary>
    public static async Task<(Guid Id, long Version)> CreateAsync(KeelSession session, ObjectSetWrite set, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(set);
        var user = session.User;
        List<(Guid, long)> rows;
        try
        {
            rows = await session.RunFrameworkAsync(Command($"""
                INSERT INTO {Table} (tenant_id, name, scope, scope_owner, owner_id, owner_name, entity_id, caption, definition, updated_by)
                VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $5) RETURNING id, version
                """, user.TenantId, Text(set.Name), Small(Scope(set.Kind)), Uuid(ScopeOwner(set.Kind, user.UserId)), Uuid(user.UserId),
                Text(Clip(user.UserName, 200)), Text(set.EntityId), Text(set.Caption), Json(set.DefinitionJson)),
                static r => (r.GetGuid(0), r.GetInt64(1)), ct);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw Duplicate();
        }
        var (id, version) = rows[0];
        session.RecordFrameworkAudit(AuditEntity, id, AuditOp.Create, Changes(null, set));
        return (id, version);
    }

    /// <summary>
    /// Replaces caption and definition of the visible set <paramref name="id"/> (name, entity and scope never change). Missing or another
    /// user's personal set ⇒ 404; <paramref name="expectedVersion"/> mismatch ⇒ 409. Audited with the changes. Returns the new version.
    /// </summary>
    public static async Task<long> UpdateAsync(KeelSession session, ModelRegistry registry, Guid id, ObjectSetWrite set, long? expectedVersion,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(set);
        var current = await LockAsync(session, registry, id, expectedVersion, ct);
        var version = (await session.RunFrameworkAsync(Command($"""
            UPDATE {Table} SET caption = $3, definition = $4, version = version + 1, updated_at = now(), updated_by = $5
            WHERE tenant_id = $1 AND id = $2 RETURNING version
            """, session.User.TenantId, Uuid(id), Text(set.Caption), Json(set.DefinitionJson), Uuid(session.User.UserId)),
            static r => r.GetInt64(0), ct))[0];
        session.RecordFrameworkAudit(AuditEntity, id, AuditOp.Update, Changes(current, set));
        return version;
    }

    /// <summary>Deletes the visible set <paramref name="id"/> (404 / 409 like <see cref="UpdateAsync"/>). Audited as a delete.</summary>
    public static async Task DeleteAsync(KeelSession session, ModelRegistry registry, Guid id, long? expectedVersion, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var current = await LockAsync(session, registry, id, expectedVersion, ct);
        await session.RunFrameworkAsync(Command($"DELETE FROM {Table} WHERE tenant_id = $1 AND id = $2 RETURNING id", session.User.TenantId, Uuid(id)),
            static r => r.GetGuid(0), ct);
        session.RecordFrameworkAudit(AuditEntity, id, AuditOp.Delete, Changes(current, null));
    }

    /// <summary>The visible row, locked for the transaction; 404 when missing or not visible, 409 on a version mismatch.</summary>
    public static async Task<(ObjectSetDefinition Definition, string DefinitionJson)> LockAsync(KeelSession session, ModelRegistry registry, Guid id,
        long? expectedVersion, CancellationToken ct)
    {
        var rows = await session.RunFrameworkAsync(Command($"SELECT {Columns} FROM {Table} WHERE {Visible} AND id = $3 FOR UPDATE",
            session.User.TenantId, Uuid(session.User.UserId), Uuid(id)), r => (Read(r, registry), r.GetString(7)), ct);
        if (rows.Count == 0) throw new KeelNotFoundException();
        if (expectedVersion is { } e && e != rows[0].Item1.Version) throw new KeelConcurrencyException();
        return rows[0];
    }

    public static KeelConflictException Duplicate() => new("An object set with this name already exists.");

    /// <summary>The definition of a row (target entity computed from the model; empty when the model no longer has the entity or relation).</summary>
    private static ObjectSetDefinition Read(NpgsqlDataReader r, ModelRegistry registry)
    {
        var entityId = r.GetString(5);
        var parsed = ObjectSetJson.ParseDefinition(r.GetString(7));
        var target = registry.Find(entityId) is { Kind: EntityKind.Entity } entity ? ObjectSetRules.Target(registry, entity, parsed.Traverse)?.Id : null;
        return new ObjectSetDefinition
        {
            Id = r.GetGuid(0),
            Name = r.GetString(1),
            Kind = r.GetInt16(2) == 2 ? ObjectSetKind.Tenant : ObjectSetKind.User,
            OwnerId = r.GetGuid(3),
            OwnerName = r.GetString(4),
            EntityId = entityId,
            TargetEntityId = target ?? "",
            Caption = r.GetString(6),
            Criteria = parsed.Criteria,
            Traverse = parsed.Traverse,
            Sort = parsed.Sort,
            Captions = parsed.Captions,
            Version = r.GetInt64(8),
            CreatedAt = r.GetFieldValue<DateTimeOffset>(9),
            UpdatedAt = r.GetFieldValue<DateTimeOffset>(10),
        };
    }

    /// <summary>Audit changes <c>[{"m","o","n"}]</c> of name, entity, scope, caption and definition.</summary>
    private static string Changes((ObjectSetDefinition Definition, string Json)? before, ObjectSetWrite? after)
    {
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartArray();
            var b = before?.Definition;
            Change(w, "name", b?.Name, after?.Name ?? (before is null ? null : b!.Name));
            Change(w, "entity", b?.EntityId, after?.EntityId ?? b?.EntityId);
            Change(w, "scope", b is null ? null : ObjectSetDefinition.KindName(b.Kind), after is null ? null : ObjectSetDefinition.KindName(after.Kind));
            Change(w, "caption", b?.Caption, after?.Caption);
            Change(w, "definition", before?.Json, after?.DefinitionJson);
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

    private static short Scope(ObjectSetKind kind) => kind == ObjectSetKind.Tenant ? (short)2 : (short)1;
    private static Guid ScopeOwner(ObjectSetKind kind, Guid user) => kind == ObjectSetKind.Tenant ? Guid.Empty : user;
    private static string Clip(string value, int max) => value.Length <= max ? value : value[..max];

    /// <summary>Runs <c>[tenant command, sql]</c>; <c>$1</c> = tenant, <c>$2</c> = user, then <paramref name="parameters"/>.</summary>
    private async Task<List<T>> ReadAsync<T>(CriteriaContext ctx, string sql, NpgsqlParameter[] parameters, Func<NpgsqlDataReader, T> read,
        CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(dataSource.ContextCommand(ctx));
        var command = new NpgsqlBatchCommand(sql);
        command.Parameters.Add(Uuid(ctx.TenantId));
        command.Parameters.Add(Uuid(ctx.UserId));
        foreach (var p in parameters) command.Parameters.Add(p);
        batch.BatchCommands.Add(command);
        var rows = new List<T>();
        try
        {
            await using var reader = await batch.ExecuteReaderAsync(ct);
            await reader.NextResultAsync(ct);
            while (await reader.ReadAsync(ct)) rows.Add(read(reader));
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UndefinedTable)
        {
            // Not migrated yet (keel migrate diff adds keel.object_set): no stored sets, code sets still work.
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
    private static NpgsqlParameter Small(short value) => new NpgsqlParameter<short> { TypedValue = value, NpgsqlDbType = NpgsqlDbType.Smallint };
    private static NpgsqlParameter Json(string value) => new NpgsqlParameter<string> { TypedValue = value, NpgsqlDbType = NpgsqlDbType.Jsonb };
}
