using Keel.Runtime;
using Keel.Runtime.Audit;
using Keel.Runtime.Query;
using Keel.Runtime.Security;
using Keel.Runtime.Users;
using Npgsql;
using static Keel.Data.Postgres.Users.PgUserDirectory;

namespace Keel.Data.Postgres.Users;

/// <summary>A user of the directory as user administrators see it.</summary>
public sealed record DirectoryUser(Guid UserId, string? DisplayName, string? Email, IReadOnlyList<string> TokenRoles,
    IReadOnlyList<string> Roles, bool Active, DateTimeOffset FirstSeen, DateTimeOffset LastSeen, long Version)
{
    public UserRoles ToRoles() => new(UserId, Active, TokenRoles, Roles);
}

/// <summary>Which users a listing returns.</summary>
public enum UserStatusFilter : byte { All, Active, Inactive }

/// <summary>
/// User administration on <c>keel.users</c>: listing and reading (own connection, tenant context + explicit tenant predicate) and role /
/// status changes inside a <see cref="KeelSession"/> transaction. A change locks the tenant row first (changes of one tenant are
/// serialized, so two administrators cannot demote each other at the same time), applies <see cref="UserRoleRules"/>, keeps at least
/// one active administrator and records a <see cref="AuditEntity"/> audit row (object id = user id) with the session's commit.
/// </summary>
public sealed class PgUserStore(KeelPostgresDataSource dataSource)
{
    /// <summary>Entity id of the user administration audit rows.</summary>
    public const string AuditEntity = "Keel.User";
    public const int MaxTake = 200;
    private const string Users = "keel.users";
    private const string Columns = "user_id, display_name, email, token_roles::text, roles::text, active, first_seen, last_seen, version";

    /// <summary>A page of the tenant's users (search over name and email, case-insensitive), ordered by name; plus the total count.</summary>
    public async Task<(List<DirectoryUser> Items, long Total)> ListAsync(CriteriaContext ctx, string? search, UserStatusFilter status,
        int skip, int take, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var like = string.IsNullOrWhiteSpace(search) ? null : "%" + Keel.Runtime.Sql.SqlText.EscapeLike(search.Trim()) + "%";
        var where = "tenant_id = $1" + status switch
        {
            UserStatusFilter.Active => " AND active",
            UserStatusFilter.Inactive => " AND NOT active",
            _ => "",
        } + (like is null ? "" : $" AND ({Fold("display_name", "$2")} OR {Fold("email", "$2")})");
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(dataSource.ContextCommand(ctx));
        batch.BatchCommands.Add(Command($"""
            SELECT {Columns}, count(*) OVER () FROM {Users} WHERE {where}
            ORDER BY display_name NULLS LAST, user_id OFFSET {Math.Max(0, skip)} LIMIT {Math.Clamp(take, 1, MaxTake)}
            """, ctx.TenantId, like is null ? [] : [Text(like)]));
        await using var reader = await batch.ExecuteReaderAsync(ct);
        await reader.NextResultAsync(ct);
        var items = new List<DirectoryUser>();
        long total = 0;
        while (await reader.ReadAsync(ct))
        {
            items.Add(Read(reader));
            total = reader.GetInt64(9);
        }
        if (items.Count == 0 && skip > 0) total = await CountAsync(ctx, where, like, ct);
        return (items, total);
    }

    private async Task<long> CountAsync(CriteriaContext ctx, string where, string? like, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(dataSource.ContextCommand(ctx));
        batch.BatchCommands.Add(Command($"SELECT count(*) FROM {Users} WHERE {where}", ctx.TenantId, like is null ? [] : [Text(like)]));
        await using var reader = await batch.ExecuteReaderAsync(ct);
        await reader.NextResultAsync(ct);
        return await reader.ReadAsync(ct) ? reader.GetInt64(0) : 0;
    }

    /// <summary>One user of the caller's tenant; null for unknown ids and users of other tenants alike.</summary>
    public async Task<DirectoryUser?> GetAsync(CriteriaContext ctx, Guid userId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(dataSource.ContextCommand(ctx));
        batch.BatchCommands.Add(Command($"SELECT {Columns} FROM {Users} WHERE tenant_id = $1 AND user_id = $2", ctx.TenantId, Uuid(userId)));
        await using var reader = await batch.ExecuteReaderAsync(ct);
        await reader.NextResultAsync(ct);
        return await reader.ReadAsync(ct) ? Read(reader) : null;
    }

    /// <summary>
    /// Replaces <paramref name="userId"/>'s database roles (<see cref="UserRoleRules.PlanRoles"/>; 404 for users outside the tenant,
    /// 409 on a stale <paramref name="expectedVersion"/> or when the tenant would lose its last active administrator). Returns the user.
    /// </summary>
    public static async Task<DirectoryUser> SetRolesAsync(KeelSession session, SecurityEngine engine, RoleSource mode,
        EffectivePermissions caller, Guid userId, IReadOnlyList<string> requested, long? expectedVersion, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var tenant = session.User.TenantId;
        var target = await LockAsync(session, tenant, userId, expectedVersion, ct);
        var next = UserRoleRules.PlanRoles(engine, mode, session.User.UserId, caller, target.ToRoles(), requested);
        if (next.SequenceEqual(target.Roles.Order(StringComparer.Ordinal), StringComparer.Ordinal)) return target;
        var after = target with { Roles = next };
        await EnsureAdministratorAsync(session, engine, mode, target, after, ct);
        var version = (await session.RunFrameworkAsync(Command($"""
            UPDATE {Users} SET roles = $3, version = version + 1, updated_at = now(), updated_by = $4
            WHERE tenant_id = $1 AND user_id = $2 RETURNING version
            """, tenant, Uuid(userId), Json(UsersJson.WriteRoleArray(next)), Uuid(session.User.UserId)), static r => r.GetInt64(0), ct))[0];
        session.RecordFrameworkAudit(AuditEntity, userId, AuditOp.Update, UserRoleRules.AuditRoles(target.Roles, next));
        return after with { Version = version };
    }

    /// <summary>Activates or deactivates <paramref name="userId"/> (self and administrator protection, last administrator kept).</summary>
    public static async Task<DirectoryUser> SetActiveAsync(KeelSession session, SecurityEngine engine, RoleSource mode,
        EffectivePermissions caller, Guid userId, bool active, long? expectedVersion, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var tenant = session.User.TenantId;
        var target = await LockAsync(session, tenant, userId, expectedVersion, ct);
        UserRoleRules.CheckStatusChange(engine, mode, session.User.UserId, caller, target.ToRoles());
        if (target.Active == active) return target;
        var after = target with { Active = active };
        await EnsureAdministratorAsync(session, engine, mode, target, after, ct);
        var version = (await session.RunFrameworkAsync(Command($"""
            UPDATE {Users} SET active = $3, version = version + 1, updated_at = now(), updated_by = $4
            WHERE tenant_id = $1 AND user_id = $2 RETURNING version
            """, tenant, Uuid(userId), new NpgsqlParameter<bool> { TypedValue = active }, Uuid(session.User.UserId)), static r => r.GetInt64(0), ct))[0];
        session.RecordFrameworkAudit(AuditEntity, userId, AuditOp.Update, UserRoleRules.AuditFlag("active", target.Active, active));
        return after with { Version = version };
    }

    /// <summary>
    /// Ensures a user row (e.g. a seeded persona that has not logged in yet) with a display name, email, database roles and status, without
    /// audit (seeding and tests; system sessions only).
    /// </summary>
    public static async Task EnsureAsync(KeelSession session, Guid userId, string? displayName, string? email, IReadOnlyList<string> roles,
        bool active, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var tenant = session.User.TenantId;
        await session.RunFrameworkAsync(Command("INSERT INTO keel.tenants (tenant_id) VALUES ($1) ON CONFLICT (tenant_id) DO NOTHING RETURNING 1",
            tenant), static r => r.GetInt32(0), ct);
        await session.RunFrameworkAsync(Command($"""
            INSERT INTO {Users} AS u (tenant_id, user_id, display_name, email, roles, active) VALUES ($1, $2, $3, $4, $5, $6)
            ON CONFLICT (tenant_id, user_id) DO UPDATE SET display_name = EXCLUDED.display_name, email = EXCLUDED.email,
                roles = EXCLUDED.roles, active = EXCLUDED.active, version = u.version + 1, updated_at = now()
            RETURNING version
            """, tenant, Uuid(userId), Text(UsersJson.DisplayName(displayName)), Text(UsersJson.Email(email)),
            Json(UsersJson.WriteRoleArray(roles)), new NpgsqlParameter<bool> { TypedValue = active }), static r => r.GetInt64(0), ct);
    }

    /// <summary>Locks the tenant row and then the user row (404 when the user is not in the tenant; 409 on a version mismatch).</summary>
    private static async Task<DirectoryUser> LockAsync(KeelSession session, Guid tenant, Guid userId, long? expectedVersion, CancellationToken ct)
    {
        await session.RunFrameworkAsync(Command("SELECT 1 FROM keel.tenants WHERE tenant_id = $1 FOR UPDATE", tenant), static r => r.GetInt32(0), ct);
        var rows = await session.RunFrameworkAsync(Command($"SELECT {Columns} FROM {Users} WHERE tenant_id = $1 AND user_id = $2 FOR UPDATE",
            tenant, Uuid(userId)), Read, ct);
        if (rows.Count == 0) throw new KeelNotFoundException();
        if (expectedVersion is { } v && v != rows[0].Version) throw new KeelConcurrencyException();
        return rows[0];
    }

    /// <summary>409 <c>keel.users.lastAdministrator</c> when the change would leave the tenant without an active administrator.</summary>
    private static async Task EnsureAdministratorAsync(KeelSession session, SecurityEngine engine, RoleSource mode, DirectoryUser before,
        DirectoryUser after, CancellationToken ct)
    {
        if (!UserRoleRules.IsActiveAdministrator(engine, mode, before.ToRoles()) || UserRoleRules.IsActiveAdministrator(engine, mode, after.ToRoles()))
            return;
        var admins = Json(UsersJson.WriteRoleArray(UserRoleRules.AdministrativeRoles(engine)));
        var others = await session.RunFrameworkAsync(Command($"""
            SELECT user_id, token_roles::text, roles::text FROM {Users}
            WHERE tenant_id = $1 AND active AND user_id <> $2
              AND EXISTS (SELECT 1 FROM jsonb_array_elements_text(token_roles || roles) AS e(r) WHERE $3 ? e.r)
            """, session.User.TenantId, Uuid(before.UserId), admins),
            static r => new UserRoles(r.GetGuid(0), true, UsersJson.ReadRoleArray(r.GetString(1)), UsersJson.ReadRoleArray(r.GetString(2))), ct);
        if (UserRoleRules.WouldRemoveLastAdministrator(engine, mode, before.ToRoles(), after.ToRoles(), others))
            throw UserAdminException.Conflict(Keel.Runtime.I18n.UserMessageCodes.LastAdministrator);
    }

    internal static DirectoryUser Read(NpgsqlDataReader r) => new(
        r.GetGuid(0), r.IsDBNull(1) ? null : r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2),
        UsersJson.ReadRoleArray(r.GetString(3)), UsersJson.ReadRoleArray(r.GetString(4)), r.GetBoolean(5),
        r.GetFieldValue<DateTimeOffset>(6), r.GetFieldValue<DateTimeOffset>(7), r.GetInt64(8));
}
