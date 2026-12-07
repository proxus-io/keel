using Keel.Runtime;
using Keel.Runtime.Audit;
using Keel.Runtime.Branding;
using Keel.Runtime.Query;
using Npgsql;
using NpgsqlTypes;

namespace Keel.Data.Postgres.Branding;

/// <summary>A stored branding image (without its bytes).</summary>
public sealed record StoredBrandingImage(string Slot, string ContentType, byte[] Sha256, long Size)
{
    public string Sha256Hex => Convert.ToHexStringLower(Sha256);
}

/// <summary>A tenant's stored branding: tokens, row version (0 = nothing stored) and images.</summary>
public sealed record StoredBranding(BrandingSettings Settings, long Version, IReadOnlyList<StoredBrandingImage> Images)
{
    public static StoredBranding Default { get; } = new(BrandingSettings.Empty, 0, []);

    public StoredBrandingImage? Image(string slot) => Images.FirstOrDefault(i => i.Slot == slot);
}

/// <summary>
/// Data access for <c>keel.tenant_branding</c> / <c>keel.tenant_branding_asset</c>. Reads use their own connection with the tenant
/// context (RLS) and an explicit tenant predicate. Writes run inside a <see cref="KeelSession"/> transaction and record a
/// <c>Keel.Branding</c> audit row (object id = tenant id) that is written with the session's commit; the caller commits.
/// </summary>
public sealed class PgBrandingStore(KeelPostgresDataSource dataSource)
{
    /// <summary>Entity id of the branding audit rows.</summary>
    public const string AuditEntity = "Keel.Branding";
    private const string Settings = "keel.tenant_branding";
    private const string Assets = "keel.tenant_branding_asset";
    private const string SettingsColumns = "app_name, primary_color, radius, font, theme, version";

    /// <summary>The tenant's branding (<see cref="StoredBranding.Default"/> when nothing is stored).</summary>
    public async Task<StoredBranding> GetAsync(CriteriaContext ctx, CancellationToken ct = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(dataSource.ContextCommand(ctx));
        batch.BatchCommands.Add(Command($"SELECT {SettingsColumns} FROM {Settings} WHERE tenant_id = $1", ctx.TenantId));
        batch.BatchCommands.Add(Command($"SELECT slot, content_type, sha256, octet_length(data) FROM {Assets} WHERE tenant_id = $1 ORDER BY slot", ctx.TenantId));
        await using var reader = await batch.ExecuteReaderAsync(ct);
        await reader.NextResultAsync(ct);
        (BrandingSettings Settings, long Version)? row = await reader.ReadAsync(ct) ? ReadSettings(reader) : null;
        await reader.NextResultAsync(ct);
        var images = new List<StoredBrandingImage>();
        while (await reader.ReadAsync(ct))
            images.Add(new StoredBrandingImage(reader.GetString(0), reader.GetString(1), reader.GetFieldValue<byte[]>(2), reader.GetInt32(3)));
        return row is { } r ? new StoredBranding(r.Settings, r.Version, images) : StoredBranding.Default;
    }

    /// <summary>The bytes of one image of the tenant, or null.</summary>
    public async Task<(string ContentType, byte[] Data, byte[] Sha256)?> GetImageAsync(CriteriaContext ctx, string slot, CancellationToken ct = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var batch = new NpgsqlBatch(connection);
        batch.BatchCommands.Add(dataSource.ContextCommand(ctx));
        batch.BatchCommands.Add(Command($"SELECT content_type, data, sha256 FROM {Assets} WHERE tenant_id = $1 AND slot = $2", ctx.TenantId, Text(slot)));
        await using var reader = await batch.ExecuteReaderAsync(ct);
        await reader.NextResultAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        return (reader.GetString(0), reader.GetFieldValue<byte[]>(1), reader.GetFieldValue<byte[]>(2));
    }

    /// <summary>
    /// Replaces the tokens (images stay). <paramref name="expectedVersion"/> (If-Match; 0 = nothing stored yet) mismatch ⇒ 409. Returns
    /// the new version; the audit row (changed tokens, old and new) is written with the session's commit.
    /// </summary>
    public static async Task<long> SaveAsync(KeelSession session, BrandingSettings settings, long? expectedVersion, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(settings);
        var tenant = session.User.TenantId;
        var current = await LockAsync(session, tenant, ct);
        Expect(current?.Version ?? 0, expectedVersion);
        var version = (await session.RunFrameworkAsync(Command($"""
            INSERT INTO {Settings} AS b (tenant_id, app_name, primary_color, radius, font, theme, updated_by) VALUES ($1, $2, $3, $4, $5, $6, $7)
            ON CONFLICT (tenant_id) DO UPDATE SET app_name = EXCLUDED.app_name, primary_color = EXCLUDED.primary_color, radius = EXCLUDED.radius,
                font = EXCLUDED.font, theme = EXCLUDED.theme, version = b.version + 1, updated_at = now(), updated_by = EXCLUDED.updated_by
            RETURNING version
            """, tenant, Text(settings.AppName), Text(settings.PrimaryColor), Text(settings.Radius), Text(settings.Font), Text(settings.Theme),
            Uuid(session.User.UserId)), static r => r.GetInt64(0), ct))[0];
        var before = current?.Settings ?? BrandingSettings.Empty;
        session.RecordFrameworkAudit(AuditEntity, tenant, current is null ? AuditOp.Create : AuditOp.Update, BrandingRules.AuditChanges(before, settings));
        return version;
    }

    /// <summary>Removes the tenant's branding (tokens and images). False when nothing was stored. Audited as a delete with the old tokens.</summary>
    public static async Task<bool> ResetAsync(KeelSession session, long? expectedVersion, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var tenant = session.User.TenantId;
        var current = await LockAsync(session, tenant, ct);
        Expect(current?.Version ?? 0, expectedVersion);
        if (current is not { } row) return false;
        await session.RunFrameworkAsync(Command($"DELETE FROM {Settings} WHERE tenant_id = $1 RETURNING version", tenant), static r => r.GetInt64(0), ct);
        session.RecordFrameworkAudit(AuditEntity, tenant, AuditOp.Delete, BrandingRules.AuditChanges(row.Settings, BrandingSettings.Empty));
        return true;
    }

    /// <summary>Stores (or replaces) one image; bumps the branding version. Audited with the old and new SHA-256 (never the bytes).</summary>
    public static async Task<long> SaveImageAsync(KeelSession session, string slot, string contentType, byte[] data, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(data);
        if (!BrandingRules.ImageSlots.Contains(slot, StringComparer.Ordinal)) throw new ArgumentException("Unknown branding image slot.", nameof(slot));
        if (!BrandingRules.IsAllowedImage(contentType)) throw new ArgumentException("Branding images are PNG, JPEG or WebP.", nameof(contentType));
        var tenant = session.User.TenantId;
        var version = await TouchAsync(session, tenant, ct);
        var sha = System.Security.Cryptography.SHA256.HashData(data);
        var old = await session.RunFrameworkAsync(Command($"""
            WITH old AS (SELECT sha256 FROM {Assets} WHERE tenant_id = $1 AND slot = $2),
                 up AS (INSERT INTO {Assets} AS a (tenant_id, slot, content_type, data, sha256) VALUES ($1, $2, $3, $4, $5)
                        ON CONFLICT (tenant_id, slot) DO UPDATE SET content_type = EXCLUDED.content_type, data = EXCLUDED.data,
                            sha256 = EXCLUDED.sha256, updated_at = now() RETURNING 1)
            SELECT (SELECT sha256 FROM old), (SELECT count(*) FROM up)
            """, tenant, Text(slot), Text(contentType), Bytes(data), Bytes(sha)), static r => r.IsDBNull(0) ? null : r.GetFieldValue<byte[]>(0), ct);
        var before = old.Count > 0 && old[0] is { } o ? Convert.ToHexStringLower(o) : null;
        session.RecordFrameworkAudit(AuditEntity, tenant, AuditOp.Update, BrandingRules.AuditImageChange(slot, before, Convert.ToHexStringLower(sha)));
        return version;
    }

    /// <summary>Removes one image; null when the tenant has none in that slot, else the new branding version.</summary>
    public static async Task<long?> DeleteImageAsync(KeelSession session, string slot, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var tenant = session.User.TenantId;
        var removed = await session.RunFrameworkAsync(Command($"DELETE FROM {Assets} WHERE tenant_id = $1 AND slot = $2 RETURNING sha256",
            tenant, Text(slot)), static r => r.GetFieldValue<byte[]>(0), ct);
        if (removed.Count == 0) return null;
        var version = await TouchAsync(session, tenant, ct);
        session.RecordFrameworkAudit(AuditEntity, tenant, AuditOp.Update, BrandingRules.AuditImageChange(slot, Convert.ToHexStringLower(removed[0]), null));
        return version;
    }

    private static void Expect(long current, long? expected)
    {
        if (expected is { } e && e != current) throw new KeelConcurrencyException();
    }

    /// <summary>The tenant's row, locked for the rest of the transaction (null when there is none).</summary>
    private static async Task<(BrandingSettings Settings, long Version)?> LockAsync(KeelSession session, Guid tenant, CancellationToken ct)
    {
        var rows = await session.RunFrameworkAsync(Command($"SELECT {SettingsColumns} FROM {Settings} WHERE tenant_id = $1 FOR UPDATE", tenant),
            ReadSettings, ct);
        return rows.Count == 0 ? null : rows[0];
    }

    /// <summary>Creates the (empty) branding row if needed and bumps its version.</summary>
    private static async Task<long> TouchAsync(KeelSession session, Guid tenant, CancellationToken ct) =>
        (await session.RunFrameworkAsync(Command($"""
            INSERT INTO {Settings} AS b (tenant_id, updated_by) VALUES ($1, $2)
            ON CONFLICT (tenant_id) DO UPDATE SET version = b.version + 1, updated_at = now(), updated_by = EXCLUDED.updated_by
            RETURNING version
            """, tenant, Uuid(session.User.UserId)), static r => r.GetInt64(0), ct))[0];

    private static (BrandingSettings, long) ReadSettings(NpgsqlDataReader r)
    {
        string? S(int i) => r.IsDBNull(i) ? null : r.GetString(i);
        return (new BrandingSettings(S(0), S(1), S(2), S(3), S(4)), r.GetInt64(5));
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

    private static NpgsqlParameter Text(string? value) => value is null
        ? new NpgsqlParameter { Value = DBNull.Value, NpgsqlDbType = NpgsqlDbType.Text }
        : new NpgsqlParameter<string> { TypedValue = value, NpgsqlDbType = NpgsqlDbType.Text };

    private static NpgsqlParameter Bytes(byte[] value) => new NpgsqlParameter<byte[]> { TypedValue = value, NpgsqlDbType = NpgsqlDbType.Bytea };
}
