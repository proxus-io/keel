using Keel.Runtime;
using Keel.Runtime.Audit;
using Keel.Runtime.Users;
using Npgsql;
using static Keel.Data.Postgres.Users.PgUserDirectory;

namespace Keel.Data.Postgres.Users;

/// <summary>A tenant as the system operator sees it.</summary>
public sealed record TenantInfo(Guid TenantId, string? DisplayName, DateTimeOffset CreatedAt, bool Suspended, long UserCount,
    long ActiveUserCount, long Version);

/// <summary>
/// The system operator's view of <c>keel.tenants</c>. Listing crosses the tenant boundary: it runs in a transaction with no tenant and the
/// transaction-local <c>app.operator = 'on'</c>, which only the read-only <see cref="Ddl.PgUserTables.OperatorPolicy"/> honours. A change
/// (<see cref="UpdateAsync"/>) runs in a <see cref="KeelSession"/> opened in the target tenant's context, so the normal tenant policy
/// applies and the <see cref="AuditEntity"/> row lands in that tenant's hash chain with the operator as actor.
/// </summary>
public sealed class PgTenantStore(KeelPostgresDataSource dataSource)
{
    /// <summary>Entity id of the tenant audit rows.</summary>
    public const string AuditEntity = "Keel.Tenant";
    public const int MaxTake = 200;
    private const string Columns = """
        t.tenant_id, t.display_name, t.created_at, t.suspended,
        (SELECT count(*) FROM keel.users u WHERE u.tenant_id = t.tenant_id),
        (SELECT count(*) FROM keel.users u WHERE u.tenant_id = t.tenant_id AND u.active), t.version
        """;

    /// <summary>A page of every tenant (search over the display name or the id text), oldest first; plus the total count.</summary>
    public async Task<(List<TenantInfo> Items, long Total)> ListAsync(Guid operatorId, string? search, int skip, int take, CancellationToken ct = default)
    {
        var like = string.IsNullOrWhiteSpace(search) ? null : "%" + Keel.Runtime.Sql.SqlText.EscapeLike(search.Trim()) + "%";
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using var batch = new NpgsqlBatch(connection, transaction);
        var context = new NpgsqlBatchCommand(dataSource.StatementTimeout > TimeSpan.Zero
            ? "SELECT set_config('app.tenant_id', '', true), set_config('app.user_id', $1, true), set_config('app.operator', 'on', true), set_config('statement_timeout', $2, true)"
            : "SELECT set_config('app.tenant_id', '', true), set_config('app.user_id', $1, true), set_config('app.operator', 'on', true)");
        context.Parameters.Add(new NpgsqlParameter<string> { TypedValue = operatorId.ToString("D") });
        if (dataSource.StatementTimeout > TimeSpan.Zero)
            context.Parameters.Add(new NpgsqlParameter<string>
            {
                TypedValue = ((long)Math.Ceiling(dataSource.StatementTimeout.TotalMilliseconds)).ToString(System.Globalization.CultureInfo.InvariantCulture),
            });
        batch.BatchCommands.Add(context);
        var query = new NpgsqlBatchCommand($"""
            SELECT {Columns}, count(*) OVER () FROM keel.tenants t
            {(like is null ? "" : $"WHERE {Fold("t.display_name", "$1")} OR t.tenant_id::text LIKE lower($1)")}
            ORDER BY t.created_at, t.tenant_id OFFSET {Math.Max(0, skip)} LIMIT {Math.Clamp(take, 1, MaxTake)}
            """);
        if (like is not null) query.Parameters.Add(Text(like));
        batch.BatchCommands.Add(query);
        var items = new List<TenantInfo>();
        long total = 0;
        await using (var reader = await batch.ExecuteReaderAsync(ct))
        {
            await reader.NextResultAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                items.Add(Read(reader));
                total = reader.GetInt64(7);
            }
        }
        await transaction.CommitAsync(ct);
        return (items, total);
    }

    /// <summary>
    /// Renames and / or suspends the session's tenant (the session is opened in the target tenant for the operator). 404 when the tenant has
    /// never been seen. Audited per changed member. Returns the tenant.
    /// </summary>
    public static async Task<TenantInfo> UpdateAsync(KeelSession session, TenantPatch patch, long? expectedVersion = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(patch);
        var tenant = session.User.TenantId;
        var rows = await session.RunFrameworkAsync(Command($"SELECT {Columns} FROM keel.tenants t WHERE t.tenant_id = $1 FOR UPDATE OF t",
            tenant), Read, ct);
        if (rows.Count == 0) throw new KeelNotFoundException();
        var current = rows[0];
        if (expectedVersion is { } v && v != current.Version) throw new KeelConcurrencyException();
        var name = patch.HasDisplayName ? patch.DisplayName : current.DisplayName;
        var suspended = patch.Suspended ?? current.Suspended;
        if (string.Equals(name, current.DisplayName, StringComparison.Ordinal) && suspended == current.Suspended) return current;
        var version = (await session.RunFrameworkAsync(Command("""
            UPDATE keel.tenants SET display_name = $2, suspended = $3, version = version + 1, updated_at = now(), updated_by = $4
            WHERE tenant_id = $1 RETURNING version
            """, tenant, Text(name), new NpgsqlParameter<bool> { TypedValue = suspended }, Uuid(session.User.UserId)), static r => r.GetInt64(0), ct))[0];
        if (!string.Equals(name, current.DisplayName, StringComparison.Ordinal))
            session.RecordFrameworkAudit(AuditEntity, tenant, AuditOp.Update, UserRoleRules.AuditText("displayName", current.DisplayName, name));
        if (suspended != current.Suspended)
            session.RecordFrameworkAudit(AuditEntity, tenant, AuditOp.Update, UserRoleRules.AuditFlag("suspended", current.Suspended, suspended));
        return current with { DisplayName = name, Suspended = suspended, Version = version };
    }

    private static TenantInfo Read(NpgsqlDataReader r) => new(r.GetGuid(0), r.IsDBNull(1) ? null : r.GetString(1),
        r.GetFieldValue<DateTimeOffset>(2), r.GetBoolean(3), r.GetInt64(4), r.GetInt64(5), r.GetInt64(6));
}
