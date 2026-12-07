using Keel.Runtime.Query;
using Keel.Runtime.Users;
using Npgsql;
using NpgsqlTypes;

namespace Keel.Data.Postgres.Users;

/// <summary>The identity facts of a request, all taken from the validated token (never from a request body).</summary>
public sealed record TokenIdentity(Guid TenantId, Guid UserId, string? DisplayName, string? Email, IReadOnlyList<string> TokenRoles);

/// <summary>What the directory says about a caller: active flag, database-assigned roles and the tenant's suspension.</summary>
public sealed record DirectoryState(bool Active, IReadOnlyList<string> Roles, bool TenantSuspended);

/// <summary>A user of the tenant as the lookup shows it to every user of the tenant: id, display name and active flag (never the email).</summary>
public sealed record UserLookupItem(Guid Id, string? Name, bool Active);

/// <summary>
/// The per-request side of the user directory (<c>keel.users</c>, <c>keel.tenants</c>): records a caller from the validated token
/// (<see cref="TouchAsync"/>: upsert, first / last seen, tenant registered when first seen) or reads its state (<see cref="ReadAsync"/>),
/// and serves the tenant-wide name lookup. Every statement runs with the tenant context (RLS) and an explicit tenant predicate.
/// </summary>
public sealed class PgUserDirectory(KeelPostgresDataSource dataSource)
{
    public const int MaxLookupTake = 50;
    public const int MaxLookupIds = 100;
    private const string Users = "keel.users";
    private const string Tenants = "keel.tenants";

    /// <summary>Upserts the caller (identity from the token, last seen now; a missing name or email keeps the stored one) and registers
    /// its tenant on first sight; returns the caller's state.</summary>
    public async Task<DirectoryState> TouchAsync(TokenIdentity identity, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(identity);
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(dataSource.ContextCommand(new CriteriaContext(identity.UserId, identity.TenantId, DateTimeOffset.UtcNow)));
        batch.BatchCommands.Add(Command($"INSERT INTO {Tenants} (tenant_id) VALUES ($1) ON CONFLICT (tenant_id) DO NOTHING RETURNING 1",
            identity.TenantId));
        batch.BatchCommands.Add(Command($"""
            INSERT INTO {Users} AS u (tenant_id, user_id, display_name, email, token_roles) VALUES ($1, $2, $3, $4, $5)
            ON CONFLICT (tenant_id, user_id) DO UPDATE SET display_name = COALESCE(EXCLUDED.display_name, u.display_name),
                email = COALESCE(EXCLUDED.email, u.email), token_roles = EXCLUDED.token_roles, last_seen = now()
            RETURNING active, roles::text
            """, identity.TenantId, Uuid(identity.UserId), Text(identity.DisplayName), Text(identity.Email),
            Json(UsersJson.WriteRoleArray(identity.TokenRoles))));
        batch.BatchCommands.Add(Command($"SELECT suspended FROM {Tenants} WHERE tenant_id = $1", identity.TenantId));
        await using var reader = await batch.ExecuteReaderAsync(ct);
        await reader.NextResultAsync(ct); // tenant insert
        await reader.NextResultAsync(ct); // user upsert
        var (active, roles) = await reader.ReadAsync(ct) ? (reader.GetBoolean(0), UsersJson.ReadRoleArray(reader.GetString(1))) : (true, []);
        await reader.NextResultAsync(ct);
        var suspended = await reader.ReadAsync(ct) && reader.GetBoolean(0);
        return new DirectoryState(active, roles, suspended);
    }

    /// <summary>The caller's state without writing; null when the caller is not in the directory yet.</summary>
    public async Task<DirectoryState?> ReadAsync(Guid tenantId, Guid userId, CancellationToken ct = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(dataSource.ContextCommand(new CriteriaContext(userId, tenantId, DateTimeOffset.UtcNow)));
        batch.BatchCommands.Add(Command($"""
            SELECT u.active, u.roles::text, COALESCE(t.suspended, false) FROM {Users} u
            LEFT JOIN {Tenants} t ON t.tenant_id = u.tenant_id
            WHERE u.tenant_id = $1 AND u.user_id = $2
            """, tenantId, Uuid(userId)));
        await using var reader = await batch.ExecuteReaderAsync(ct);
        await reader.NextResultAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        return new DirectoryState(reader.GetBoolean(0), UsersJson.ReadRoleArray(reader.GetString(1)), reader.GetBoolean(2));
    }

    /// <summary>
    /// The tenant's users for a lookup: by <paramref name="ids"/> (any status, at most <see cref="MaxLookupIds"/>) or by a case-insensitive
    /// <paramref name="search"/> over the display name (active users only), ordered by name, at most <paramref name="take"/>.
    /// </summary>
    public async Task<List<UserLookupItem>> LookupAsync(CriteriaContext ctx, string? search, IReadOnlyCollection<Guid>? ids, int take,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(dataSource.ContextCommand(ctx));
        NpgsqlBatchCommand command;
        if (ids is not null)
        {
            command = Command($"""
                SELECT user_id, display_name, active FROM {Users}
                WHERE tenant_id = $1 AND user_id IN (SELECT jsonb_array_elements_text($2)::uuid) ORDER BY user_id
                """, ctx.TenantId, Json(UsersJson.WriteGuidArray(ids.Take(MaxLookupIds))));
        }
        else
        {
            var like = string.IsNullOrWhiteSpace(search) ? null : "%" + Keel.Runtime.Sql.SqlText.EscapeLike(search.Trim()) + "%";
            command = Command($"""
                SELECT user_id, display_name, active FROM {Users} WHERE tenant_id = $1 AND active
                {(like is null ? "" : "AND " + Fold("display_name", "$2"))}
                ORDER BY display_name NULLS LAST, user_id LIMIT {Math.Clamp(take, 1, MaxLookupTake)}
                """, ctx.TenantId, like is null ? [] : [Text(like)]);
        }
        batch.BatchCommands.Add(command);
        await using var reader = await batch.ExecuteReaderAsync(ct);
        await reader.NextResultAsync(ct);
        var items = new List<UserLookupItem>();
        while (await reader.ReadAsync(ct))
            items.Add(new UserLookupItem(reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetBoolean(2)));
        return items;
    }

    /// <summary>Case-insensitive LIKE (same folding as entity searches).</summary>
    internal static string Fold(string column, string parameter) =>
        $"lower({column} COLLATE \"{Keel.Runtime.Text.KeelText.FoldCollation}\") LIKE lower({parameter} COLLATE \"{Keel.Runtime.Text.KeelText.FoldCollation}\")";

    internal static NpgsqlBatchCommand Command(string sql, Guid tenant, params NpgsqlParameter[] parameters)
    {
        var command = new NpgsqlBatchCommand(sql);
        command.Parameters.Add(Uuid(tenant));
        foreach (var p in parameters) command.Parameters.Add(p);
        return command;
    }

    internal static NpgsqlParameter Uuid(Guid value) => new NpgsqlParameter<Guid> { TypedValue = value, NpgsqlDbType = NpgsqlDbType.Uuid };

    internal static NpgsqlParameter Text(string? value) => value is null
        ? new NpgsqlParameter { Value = DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text }
        : new NpgsqlParameter<string> { TypedValue = value, NpgsqlDbType = NpgsqlDbType.Text };

    internal static NpgsqlParameter Json(string value) => new NpgsqlParameter<string> { TypedValue = value, NpgsqlDbType = NpgsqlDbType.Jsonb };
}
