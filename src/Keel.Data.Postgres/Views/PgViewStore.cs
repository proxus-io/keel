using Keel.Data.Postgres.Ddl;
using Keel.Runtime.Query;
using Npgsql;
using NpgsqlTypes;

namespace Keel.Data.Postgres.Views;

/// <summary>A stored view diff layer row (<see cref="PgSystemTables.ModelDifference"/>); <see cref="OpsJson"/> is the diff JSON array.</summary>
public sealed record StoredViewLayer(Guid Id, short Layer, string Scope, string ViewId, string OpsJson, long Version);

/// <summary>A stored list view variant of the current user (<see cref="PgSystemTables.ViewVariant"/>).</summary>
public sealed record StoredViewVariant(Guid Id, string ViewId, string Name, bool IsDefault, string StateJson, long Version);

/// <summary>Outcome of a conditional variant write.</summary>
public enum VariantWrite { Ok, NotFound, Conflict, DuplicateName }

/// <summary>
/// Data access for view layers and variants. Every call is one <see cref="NpgsqlBatch"/> (implicit transaction) led by the tenant
/// command (<c>app.tenant_id</c> / <c>app.user_id</c> for RLS); every statement also states <c>tenant_id</c> (and <c>owner_id</c> for
/// variants) explicitly. A missing table surfaces as <see cref="PostgresException"/> <c>42P01</c> (callers degrade to "no layers").
/// </summary>
public sealed class PgViewStore(KeelPostgresDataSource dataSource)
{
    public const short TenantLayer = 2, RoleLayer = 3, UserLayer = 4;
    private const string Layers = "keel.model_difference";
    private const string Variants = "keel.view_variant";
    private const string LayerColumns = "id, layer, scope, view_id, ops::text, version";
    private const string VariantColumns = "id, view_id, name, is_default, state::text, version";

    /// <summary>Tenant (2) and role (3) layers of the context's tenant, in a deterministic order.</summary>
    public Task<List<StoredViewLayer>> LoadTenantLayersAsync(CriteriaContext ctx, CancellationToken ct = default) =>
        ReadAsync(ctx, $"SELECT {LayerColumns} FROM {Layers} WHERE tenant_id = $1 AND layer IN (2, 3) ORDER BY layer, scope, view_id",
            [], ReadLayer, ct);

    /// <summary>The user (4) layers of the context's user.</summary>
    public Task<List<StoredViewLayer>> LoadUserLayersAsync(CriteriaContext ctx, CancellationToken ct = default) =>
        ReadAsync(ctx, $"SELECT {LayerColumns} FROM {Layers} WHERE tenant_id = $1 AND layer = 4 AND scope = $2 ORDER BY view_id",
            [Text(ctx.UserId.ToString("D"))], ReadLayer, ct);

    public async Task<StoredViewLayer?> GetLayerAsync(CriteriaContext ctx, short layer, string scope, string viewId, CancellationToken ct = default) =>
        (await ReadAsync(ctx, $"SELECT {LayerColumns} FROM {Layers} WHERE tenant_id = $1 AND layer = $2 AND scope = $3 AND view_id = $4",
            [Small(layer), Text(scope), Text(viewId)], ReadLayer, ct)).FirstOrDefault();

    /// <summary>Inserts or replaces a layer; with <paramref name="expectedVersion"/> the update only applies to that version. Null ⇒ conflict.</summary>
    public async Task<long?> UpsertLayerAsync(CriteriaContext ctx, short layer, string scope, string viewId, string opsJson, long? expectedVersion,
        CancellationToken ct = default)
    {
        var rows = await ReadAsync(ctx, $"""
            INSERT INTO {Layers} AS d (tenant_id, layer, scope, view_id, ops, updated_by) VALUES ($1, $2, $3, $4, $5::jsonb, $6)
            ON CONFLICT (tenant_id, layer, scope, view_id) DO UPDATE
            SET ops = EXCLUDED.ops, version = d.version + 1, updated_at = now(), updated_by = EXCLUDED.updated_by
            WHERE $7::bigint IS NULL OR d.version = $7::bigint
            RETURNING version
            """, [Small(layer), Text(scope), Text(viewId), Text(opsJson), Uuid(ctx.UserId), Version(expectedVersion)],
            static r => r.GetInt64(0), ct);
        return rows.Count == 0 ? null : rows[0];
    }

    public async Task<bool> DeleteLayerAsync(CriteriaContext ctx, short layer, string scope, string viewId, CancellationToken ct = default) =>
        (await ReadAsync(ctx, $"DELETE FROM {Layers} WHERE tenant_id = $1 AND layer = $2 AND scope = $3 AND view_id = $4 RETURNING id",
            [Small(layer), Text(scope), Text(viewId)], static r => r.GetGuid(0), ct)).Count > 0;

    public Task<List<StoredViewVariant>> ListVariantsAsync(CriteriaContext ctx, string viewId, CancellationToken ct = default) =>
        ReadAsync(ctx, $"SELECT {VariantColumns} FROM {Variants} WHERE tenant_id = $1 AND owner_id = $2 AND view_id = $3 ORDER BY name",
            [Uuid(ctx.UserId), Text(viewId)], ReadVariant, ct);

    public async Task<int> CountVariantsAsync(CriteriaContext ctx, string viewId, CancellationToken ct = default) =>
        (int)(await ReadAsync(ctx, $"SELECT count(*) FROM {Variants} WHERE tenant_id = $1 AND owner_id = $2 AND view_id = $3",
            [Uuid(ctx.UserId), Text(viewId)], static r => r.GetInt64(0), ct))[0];

    /// <summary>Creates a variant (a default one clears the user's other defaults of the view in the same transaction).</summary>
    public async Task<(VariantWrite Result, Guid Id, long Version)> CreateVariantAsync(CriteriaContext ctx, string viewId, string name,
        bool isDefault, string stateJson, CancellationToken ct = default)
    {
        try
        {
            var rows = await ReadAsync(ctx, $"""
                INSERT INTO {Variants} (tenant_id, owner_id, view_id, name, is_default, state) VALUES ($1, $2, $3, $4, $5, $6::jsonb)
                RETURNING id, version
                """, [Uuid(ctx.UserId), Text(viewId), Text(name), Bool(isDefault), Text(stateJson)],
                static r => (r.GetGuid(0), r.GetInt64(1)), ct, isDefault ? ClearDefaults(ctx, viewId, null) : null);
            return (VariantWrite.Ok, rows[0].Item1, rows[0].Item2);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return (VariantWrite.DuplicateName, Guid.Empty, 0);
        }
    }

    public async Task<(VariantWrite Result, long Version)> UpdateVariantAsync(CriteriaContext ctx, string viewId, Guid id, string name,
        bool isDefault, string stateJson, long? expectedVersion, CancellationToken ct = default)
    {
        try
        {
            var rows = await ReadAsync(ctx, $"""
                UPDATE {Variants} SET name = $5, is_default = $6, state = $7::jsonb, version = version + 1, updated_at = now()
                WHERE tenant_id = $1 AND owner_id = $2 AND view_id = $3 AND id = $4 AND ($8::bigint IS NULL OR version = $8::bigint)
                RETURNING version
                """, [Uuid(ctx.UserId), Text(viewId), Uuid(id), Text(name), Bool(isDefault), Text(stateJson), Version(expectedVersion)],
                static r => r.GetInt64(0), ct, isDefault ? ClearDefaults(ctx, viewId, id) : null);
            if (rows.Count > 0) return (VariantWrite.Ok, rows[0]);
            return (await ExistsAsync(ctx, viewId, id, ct) ? VariantWrite.Conflict : VariantWrite.NotFound, 0);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return (VariantWrite.DuplicateName, 0);
        }
    }

    public async Task<VariantWrite> DeleteVariantAsync(CriteriaContext ctx, string viewId, Guid id, long? expectedVersion, CancellationToken ct = default)
    {
        var rows = await ReadAsync(ctx, $"""
            DELETE FROM {Variants} WHERE tenant_id = $1 AND owner_id = $2 AND view_id = $3 AND id = $4 AND ($5::bigint IS NULL OR version = $5::bigint)
            RETURNING id
            """, [Uuid(ctx.UserId), Text(viewId), Uuid(id), Version(expectedVersion)], static r => r.GetGuid(0), ct);
        if (rows.Count > 0) return VariantWrite.Ok;
        return await ExistsAsync(ctx, viewId, id, ct) ? VariantWrite.Conflict : VariantWrite.NotFound;
    }

    private async Task<bool> ExistsAsync(CriteriaContext ctx, string viewId, Guid id, CancellationToken ct) =>
        (await ReadAsync(ctx, $"SELECT 1 FROM {Variants} WHERE tenant_id = $1 AND owner_id = $2 AND view_id = $3 AND id = $4",
            [Uuid(ctx.UserId), Text(viewId), Uuid(id)], static r => r.GetInt32(0), ct)).Count > 0;

    private static NpgsqlBatchCommand ClearDefaults(CriteriaContext ctx, string viewId, Guid? except)
    {
        var command = new NpgsqlBatchCommand($"""
            UPDATE {Variants} SET is_default = false
            WHERE tenant_id = $1 AND owner_id = $2 AND view_id = $3 AND is_default AND ($4::uuid IS NULL OR id <> $4::uuid)
            RETURNING id
            """);
        command.Parameters.Add(Uuid(ctx.TenantId));
        command.Parameters.Add(Uuid(ctx.UserId));
        command.Parameters.Add(Text(viewId));
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Uuid, Value = except is { } e ? e : DBNull.Value });
        return command;
    }

    /// <summary>Runs <c>[tenant command, before?, sql]</c> in one batch (<c>before</c> must return a result set: RETURNING); <c>$1</c> is always the tenant id, then <paramref name="parameters"/>.</summary>
    private async Task<List<T>> ReadAsync<T>(CriteriaContext ctx, string sql, NpgsqlParameter[] parameters, Func<NpgsqlDataReader, T> read,
        CancellationToken ct, NpgsqlBatchCommand? before = null)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(dataSource.ContextCommand(ctx));
        if (before is not null) batch.BatchCommands.Add(before);
        var command = new NpgsqlBatchCommand(sql);
        command.Parameters.Add(Uuid(ctx.TenantId));
        foreach (var p in parameters) command.Parameters.Add(p);
        batch.BatchCommands.Add(command);
        await using var reader = await batch.ExecuteReaderAsync(ct);
        await reader.NextResultAsync(ct);
        if (before is not null) await reader.NextResultAsync(ct);
        var rows = new List<T>();
        while (await reader.ReadAsync(ct)) rows.Add(read(reader));
        return rows;
    }

    private static StoredViewLayer ReadLayer(NpgsqlDataReader r) =>
        new(r.GetGuid(0), r.GetInt16(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetInt64(5));

    private static StoredViewVariant ReadVariant(NpgsqlDataReader r) =>
        new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetBoolean(3), r.GetString(4), r.GetInt64(5));

    private static NpgsqlParameter Uuid(Guid value) => new NpgsqlParameter<Guid> { TypedValue = value };
    private static NpgsqlParameter Text(string value) => new NpgsqlParameter<string> { TypedValue = value };
    private static NpgsqlParameter Small(short value) => new NpgsqlParameter<short> { TypedValue = value };
    private static NpgsqlParameter Bool(bool value) => new NpgsqlParameter<bool> { TypedValue = value };
    private static NpgsqlParameter Version(long? value) =>
        new() { NpgsqlDbType = NpgsqlDbType.Bigint, Value = value is { } v ? v : DBNull.Value };
}
