using Keel.Runtime;
using Keel.Runtime.Audit;
using Keel.Runtime.Query;
using Keel.Runtime.Settings;
using Npgsql;
using NpgsqlTypes;

namespace Keel.Data.Postgres.Settings;

/// <summary>A stored settings layer and its row version (0 = nothing stored).</summary>
public sealed record StoredSettings(SettingsLayer Layer, long Version)
{
    public static StoredSettings None { get; } = new(SettingsLayer.Empty, 0);
}

/// <summary>
/// Data access for <c>keel.tenant_settings</c> (organization defaults and locks) and <c>keel.user_settings</c> (personal preferences).
/// Reads use their own connection with the tenant and user context (RLS: tenant policy on both, owner policy on the user table) and
/// explicit tenant / user predicates; stored values are re-validated against the current schema. Writes run inside a
/// <see cref="KeelSession"/> transaction (read-only view-as sessions cannot write); organization changes record a <c>Keel.Settings</c>
/// audit row (object id = tenant id) with the commit. The caller commits.
/// </summary>
public sealed class PgSettingsStore(KeelPostgresDataSource dataSource)
{
    /// <summary>Entity id of the organization-settings audit rows.</summary>
    public const string AuditEntity = "Keel.Settings";
    private const string TenantTable = "keel.tenant_settings";
    private const string UserTable = "keel.user_settings";

    /// <summary>The tenant layer and — unless <paramref name="includeUser"/> is false (view-as) — the caller's own layer.</summary>
    public async Task<(StoredSettings Tenant, StoredSettings User)> GetAsync(CriteriaContext ctx, SettingsSchema schema, bool includeUser,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(schema);
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(dataSource.ContextCommand(ctx));
        batch.BatchCommands.Add(Command($"SELECT entries::text, locked::text, version FROM {TenantTable} WHERE tenant_id = $1", ctx.TenantId));
        if (includeUser)
            batch.BatchCommands.Add(Command($"SELECT entries::text, version FROM {UserTable} WHERE tenant_id = $1 AND user_id = $2",
                ctx.TenantId, Uuid(ctx.UserId)));
        await using var reader = await batch.ExecuteReaderAsync(ct);
        await reader.NextResultAsync(ct);
        var tenant = await reader.ReadAsync(ct)
            ? new StoredSettings(SettingsRules.ReadStored(schema, reader.GetString(0), reader.GetString(1)), reader.GetInt64(2))
            : StoredSettings.None;
        var user = StoredSettings.None;
        if (includeUser)
        {
            await reader.NextResultAsync(ct);
            if (await reader.ReadAsync(ct)) user = new StoredSettings(SettingsRules.ReadStored(schema, reader.GetString(0), null), reader.GetInt64(1));
        }
        return (tenant, user);
    }

    /// <summary>
    /// Replaces the organization layer (values and locks). <paramref name="expectedVersion"/> (If-Match; 0 = nothing stored) mismatch ⇒ 409.
    /// Audited (changed values and locks, old and new) with the session's commit. Returns the new version.
    /// </summary>
    public static async Task<long> SaveTenantAsync(KeelSession session, SettingsSchema schema, SettingsLayer layer, long? expectedVersion,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(layer);
        var tenant = session.User.TenantId;
        var current = await LockTenantAsync(session, schema, tenant, ct);
        Expect(current?.Version ?? 0, expectedVersion);
        var version = (await session.RunFrameworkAsync(Command($"""
            INSERT INTO {TenantTable} AS s (tenant_id, entries, locked, updated_by) VALUES ($1, $2, $3, $4)
            ON CONFLICT (tenant_id) DO UPDATE SET entries = EXCLUDED.entries, locked = EXCLUDED.locked, version = s.version + 1,
                updated_at = now(), updated_by = EXCLUDED.updated_by
            RETURNING version
            """, tenant, Json(SettingsRules.ValuesJson(layer.Values)), Json(SettingsRules.LockedJson(layer.Locked)), Uuid(session.User.UserId)),
            static r => r.GetInt64(0), ct))[0];
        var before = current?.Layer ?? SettingsLayer.Empty;
        session.RecordFrameworkAudit(AuditEntity, tenant, current is null ? AuditOp.Create : AuditOp.Update, SettingsRules.AuditChanges(before, layer));
        return version;
    }

    /// <summary>Removes the organization layer (back to the application defaults). False when nothing was stored. Audited as a delete.</summary>
    public static async Task<bool> ResetTenantAsync(KeelSession session, SettingsSchema schema, long? expectedVersion, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var tenant = session.User.TenantId;
        var current = await LockTenantAsync(session, schema, tenant, ct);
        Expect(current?.Version ?? 0, expectedVersion);
        if (current is null) return false;
        await session.RunFrameworkAsync(Command($"DELETE FROM {TenantTable} WHERE tenant_id = $1 RETURNING version", tenant), static r => r.GetInt64(0), ct);
        session.RecordFrameworkAudit(AuditEntity, tenant, AuditOp.Delete, SettingsRules.AuditChanges(current.Layer, SettingsLayer.Empty));
        return true;
    }

    /// <summary>Replaces the session user's preferences (optional If-Match on their version). Returns the new version.</summary>
    public static async Task<long> SaveUserAsync(KeelSession session, SettingsLayer layer, long? expectedVersion, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(layer);
        var (tenant, user) = (session.User.TenantId, session.User.UserId);
        if (expectedVersion is { } e) Expect(await UserVersionAsync(session, tenant, user, ct), e);
        return (await session.RunFrameworkAsync(Command($"""
            INSERT INTO {UserTable} AS s (tenant_id, user_id, entries) VALUES ($1, $2, $3)
            ON CONFLICT (tenant_id, user_id) DO UPDATE SET entries = EXCLUDED.entries, version = s.version + 1, updated_at = now()
            RETURNING version
            """, tenant, Uuid(user), Json(SettingsRules.ValuesJson(layer.Values))), static r => r.GetInt64(0), ct))[0];
    }

    /// <summary>Removes the session user's preferences. False when nothing was stored.</summary>
    public static async Task<bool> ResetUserAsync(KeelSession session, long? expectedVersion, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var (tenant, user) = (session.User.TenantId, session.User.UserId);
        if (expectedVersion is { } e) Expect(await UserVersionAsync(session, tenant, user, ct), e);
        var removed = await session.RunFrameworkAsync(Command($"DELETE FROM {UserTable} WHERE tenant_id = $1 AND user_id = $2 RETURNING version",
            tenant, Uuid(user)), static r => r.GetInt64(0), ct);
        return removed.Count > 0;
    }

    private static async Task<long> UserVersionAsync(KeelSession session, Guid tenant, Guid user, CancellationToken ct)
    {
        var rows = await session.RunFrameworkAsync(Command($"SELECT version FROM {UserTable} WHERE tenant_id = $1 AND user_id = $2 FOR UPDATE",
            tenant, Uuid(user)), static r => r.GetInt64(0), ct);
        return rows.Count == 0 ? 0 : rows[0];
    }

    private static void Expect(long current, long? expected)
    {
        if (expected is { } e && e != current) throw new KeelConcurrencyException();
    }

    /// <summary>The tenant's row, locked for the rest of the transaction (null when there is none).</summary>
    private static async Task<StoredSettings?> LockTenantAsync(KeelSession session, SettingsSchema schema, Guid tenant, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var rows = await session.RunFrameworkAsync(Command($"SELECT entries::text, locked::text, version FROM {TenantTable} WHERE tenant_id = $1 FOR UPDATE", tenant),
            r => new StoredSettings(SettingsRules.ReadStored(schema, r.GetString(0), r.GetString(1)), r.GetInt64(2)), ct);
        return rows.Count == 0 ? null : rows[0];
    }

    /// <summary>A command whose <c>$1</c> is the tenant id, followed by <paramref name="parameters"/>.</summary>
    private static NpgsqlBatchCommand Command(string sql, Guid tenant, params NpgsqlParameter[] parameters)
    {
        var command = new NpgsqlBatchCommand(sql);
        command.Parameters.Add(Uuid(tenant));
        foreach (var p in parameters) command.Parameters.Add(p);
        return command;
    }

    private static NpgsqlParameter Uuid(Guid value) => new NpgsqlParameter<Guid> { TypedValue = value, NpgsqlDbType = NpgsqlDbType.Uuid };

    private static NpgsqlParameter Json(string value) => new NpgsqlParameter<string> { TypedValue = value, NpgsqlDbType = NpgsqlDbType.Jsonb };
}
