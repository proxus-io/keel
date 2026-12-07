namespace Keel.Data.Postgres.Ddl;

/// <summary>
/// Framework-owned tables in the <c>keel</c> schema (the module name "Keel" is reserved, so no model entity can collide). They are
/// part of every <see cref="PgSnapshot"/>: <c>keel migrate diff</c> creates them with the standard tenant row-level security, and the
/// schema check verifies them.
/// </summary>
public static class PgSystemTables
{
    public const string Schema = "keel";
    public const string ModelDifferenceEntity = "Keel.ModelDifference";
    public const string ModelDifferenceTable = "model_difference";
    public const string ViewVariantEntity = "Keel.ViewVariant";
    public const string ViewVariantTable = "view_variant";
    public const string AuditLogEntity = "Keel.AuditLog", AuditLogTable = "audit_log";
    public const string AuditHeadEntity = "Keel.AuditHead", AuditHeadTable = "audit_head";
    public const string OutboxEntity = "Keel.Outbox", OutboxTable = "outbox";
    public const string OutboxDispatchPolicy = "keel_outbox_dispatch";
    public const string FileEntity = "Keel.File", FileTable = "file";
    public const string NumberSequenceEntity = "Keel.NumberSequence", NumberSequenceTable = "number_sequence";
    public const string BrandingEntity = "Keel.Branding", BrandingTable = "tenant_branding";
    public const string BrandingAssetEntity = "Keel.BrandingAsset", BrandingAssetTable = "tenant_branding_asset";
    public const string ImportJobEntity = "Keel.ImportJob", ImportJobTable = "import";
    public const string TenantSettingsEntity = "Keel.TenantSettings", TenantSettingsTable = "tenant_settings";
    public const string UserSettingsEntity = "Keel.UserSettings", UserSettingsTable = "user_settings";
    public const string AttachmentEntity = "Keel.Attachment", AttachmentTable = "attachment";
    public const string UserDeviceEntity = "Keel.UserDevice", UserDeviceTable = "user_device";

    private const string Tenant = PgSchemaBuilder.TenantColumn;
    private const string C = PgSchemaBuilder.TextCollation;

    /// <summary>
    /// View diff layers stored per tenant: <c>layer</c> 2 = tenant (scope ''), 3 = role (scope = role name), 4 = user (scope = user id).
    /// One row per (tenant, layer, scope, view); <c>ops</c> is the validated diff JSON array.
    /// </summary>
    public static readonly PgTable ModelDifference = new(
        ModelDifferenceEntity, Schema, ModelDifferenceTable,
        [
            new(Tenant, "uuid", Nullable: false),
            new("id", "uuid", Nullable: false, Default: "uuidv7()"),
            new("layer", "smallint", Nullable: false),
            new("scope", "text", Nullable: false, Collation: C),
            new("view_id", "text", Nullable: false, Collation: C),
            new("ops", "jsonb", Nullable: false),
            new("version", "bigint", Nullable: false, Default: "1"),
            new("updated_at", "timestamptz", Nullable: false, Default: "now()"),
            new("updated_by", "uuid", Nullable: false),
        ],
        [Tenant, "id"], [],
        [new(PgNames.Of("uq", ModelDifferenceTable, "layer_scope_view"), [Tenant, "layer", "scope", "view_id"], Unique: true)],
        [new(PgNames.Of("ck", ModelDifferenceTable, "layer"), "\"layer\" IN (2, 3, 4)")],
        []);

    /// <summary>Saved list view variants: visible to their owner only (RESTRICTIVE owner policy on top of the tenant policy).</summary>
    public static readonly PgTable ViewVariant = new(
        ViewVariantEntity, Schema, ViewVariantTable,
        [
            new(Tenant, "uuid", Nullable: false),
            new("id", "uuid", Nullable: false, Default: "uuidv7()"),
            new("owner_id", "uuid", Nullable: false),
            new("view_id", "text", Nullable: false, Collation: C),
            new("name", "text", Nullable: false, Collation: C),
            new("is_default", "boolean", Nullable: false, Default: "false"),
            new("shared_role", "text", Nullable: true, Collation: C),
            new("state", "jsonb", Nullable: false),
            new("version", "bigint", Nullable: false, Default: "1"),
            new("created_at", "timestamptz", Nullable: false, Default: "now()"),
            new("updated_at", "timestamptz", Nullable: false, Default: "now()"),
        ],
        [Tenant, "id"], [],
        [
            new(PgNames.Of("uq", ViewVariantTable, "owner_view_name"), [Tenant, "owner_id", "view_id", "name"], Unique: true),
        ],
        [new(PgNames.Of("ck", ViewVariantTable, "name"), "char_length(\"name\") BETWEEN 1 AND 100")],
        [],
        OwnerColumn: "owner_id");

    /// <summary>
    /// The audit trail: one row per (object, operation) per commit, written in the commit transaction. Append-only for the application
    /// role (SELECT, INSERT), tenant RLS, monthly range partitions on <c>at</c> (a DEFAULT partition catches rows without one; see
    /// <c>keel audit partitions</c>). <c>changes</c> is text, not jsonb, so the stored bytes are the hashed bytes. Each row carries its
    /// SHA-256 and the chain hash of its block (one block per statement; see <c>AuditHash</c>).
    /// </summary>
    public static readonly PgTable AuditLog = new(
        AuditLogEntity, Schema, AuditLogTable,
        [
            new(Tenant, "uuid", Nullable: false),
            new("id", "uuid", Nullable: false, Default: "uuidv7()"),
            new("at", "timestamptz", Nullable: false),
            new("user_id", "uuid", Nullable: false),
            new("user_name", "text", Nullable: false, Collation: C),
            new("op", "smallint", Nullable: false),
            new("entity_id", "text", Nullable: false, Collation: C),
            new("object_id", "uuid", Nullable: false),
            new("root_entity_id", "text", Nullable: true, Collation: C),
            new("root_id", "uuid", Nullable: true),
            new("changes", "text", Nullable: false, Collation: C),
            new("reason", "text", Nullable: true, Collation: C),
            new("trace_id", "text", Nullable: true, Collation: C),
            new("block_seq", "bigint", Nullable: false),
            new("block_pos", "integer", Nullable: false),
            new("row_hash", "bytea", Nullable: false),
            new("chain_hash", "bytea", Nullable: false),
            // How the change arrived when not through the REST API / UI (e.g. "mcp"); part of the row hash only when set.
            new("channel", "text", Nullable: true, Collation: C),
        ],
        [Tenant, "at", "id"], [],
        [
            new(PgNames.Of("ix", AuditLogTable, "object"), [Tenant, "entity_id", "object_id", "at"]),
            new(PgNames.Of("ix", AuditLogTable, "root"), [Tenant, "root_entity_id", "root_id", "at"]),
            new(PgNames.Of("uq", AuditLogTable, "block"), [Tenant, "block_seq", "block_pos", "at"], Unique: true),
        ],
        [new(PgNames.Of("ck", AuditLogTable, "op"), "\"op\" BETWEEN 1 AND 6")],
        [],
        PartitionBy: "RANGE (\"at\")",
        AppPrivileges: "SELECT, INSERT");

    /// <summary>Per-tenant head of the audit hash chain (last block number and chain hash), locked by each audited commit.</summary>
    public static readonly PgTable AuditHead = new(
        AuditHeadEntity, Schema, AuditHeadTable,
        [
            new(Tenant, "uuid", Nullable: false),
            new("seq", "bigint", Nullable: false, Default: "0"),
            new("hash", "bytea", Nullable: false, Default: "decode(repeat('00', 32), 'hex')"),
            new("updated_at", "timestamptz", Nullable: false, Default: "now()"),
        ],
        [Tenant], [], [], [], [],
        AppPrivileges: "SELECT, INSERT, UPDATE");

    /// <summary>
    /// The transactional outbox: one row per (event, consumer), written in the commit transaction (INSERT only for the application
    /// role). The dispatcher role <c>keel_dispatcher</c> claims, completes and fails rows of every tenant (its own permissive policy).
    /// </summary>
    public static readonly PgTable Outbox = new(
        OutboxEntity, Schema, OutboxTable,
        [
            new(Tenant, "uuid", Nullable: false),
            new("id", "uuid", Nullable: false, Default: "uuidv7()"),
            new("consumer", "text", Nullable: false, Collation: C),
            new("topic", "text", Nullable: false, Collation: C),
            new("payload", "text", Nullable: false, Collation: C),
            new("user_id", "uuid", Nullable: true),
            new("trace_parent", "text", Nullable: true, Collation: C),
            new("created_at", "timestamptz", Nullable: false, Default: "now()"),
            new("available_at", "timestamptz", Nullable: false, Default: "now()"),
            new("attempts", "integer", Nullable: false, Default: "0"),
            new("last_error", "text", Nullable: true, Collation: C),
            new("dead", "boolean", Nullable: false, Default: "false"),
        ],
        [Tenant, "id"], [],
        [new(PgNames.Of("ix", OutboxTable, "due"), ["consumer", "dead", "available_at"])],
        [], [],
        AppPrivileges: "INSERT",
        Policies: [new PgPolicy(OutboxDispatchPolicy, PostgresDdl.DispatcherRole, "true", "true")],
        Grants: [new PgGrant(PostgresDdl.DispatcherRole, "SELECT, UPDATE, DELETE")]);

    /// <summary>
    /// Metadata of uploaded files (the bytes live in the blob store under <c>{tenant}/{id}</c>). <c>state</c>: 0 pending (uploaded, not
    /// yet saved in a member; visible to its uploader only), 1 attached (to owner entity / id / member), 2 detached (replaced, cleared or
    /// its owner deleted; removed after a grace period), 3 quarantined. <c>scan</c>: 0 not scanned, 1 clean, 2 infected, 3 skipped.
    /// Entity file members reference <c>(tenant_id, id)</c> with NO ACTION, so an attached file can never be deleted.
    /// </summary>
    public static readonly PgTable File = new(
        FileEntity, Schema, FileTable,
        [
            new(Tenant, "uuid", Nullable: false),
            new("id", "uuid", Nullable: false, Default: "uuidv7()"),
            new("file_name", "text", Nullable: false, Collation: C),
            new("content_type", "text", Nullable: false, Collation: C),
            new("size", "bigint", Nullable: false),
            new("sha256", "bytea", Nullable: false),
            new("state", "smallint", Nullable: false, Default: "0"),
            new("scan", "smallint", Nullable: false, Default: "0"),
            new("created_at", "timestamptz", Nullable: false, Default: "now()"),
            new("created_by", "uuid", Nullable: false),
            new("owner_entity_id", "text", Nullable: true, Collation: C),
            new("owner_id", "uuid", Nullable: true),
            new("owner_member", "text", Nullable: true, Collation: C),
            new("detached_at", "timestamptz", Nullable: true),
        ],
        [Tenant, "id"], [],
        [
            new(PgNames.Of("ix", FileTable, "owner"), [Tenant, "owner_entity_id", "owner_id"]),
            new(PgNames.Of("ix", FileTable, "state"), [Tenant, "state", "created_at"]),
        ],
        [
            new(PgNames.Of("ck", FileTable, "state"), "\"state\" BETWEEN 0 AND 3"),
            new(PgNames.Of("ck", FileTable, "scan"), "\"scan\" BETWEEN 0 AND 3"),
            new(PgNames.Of("ck", FileTable, "size"), "\"size\" >= 0"),
        ],
        []);

    /// <summary>
    /// Per-tenant counters of <see cref="AutoNumberAttribute"/> members: one row per (entity, member, scope) holding the last number
    /// issued. The commit increments it with a row-locking upsert (<c>INSERT .. ON CONFLICT DO UPDATE .. RETURNING</c>), so numbers are
    /// unique and gapless (concurrent commits of the same scope wait for each other; a rollback also rolls the counter back). The
    /// application role may read, insert and update, never delete.
    /// </summary>
    public static readonly PgTable NumberSequence = new(
        NumberSequenceEntity, Schema, NumberSequenceTable,
        [
            new(Tenant, "uuid", Nullable: false),
            new("entity_id", "text", Nullable: false, Collation: C),
            new("member", "text", Nullable: false, Collation: C),
            new("scope", "text", Nullable: false, Collation: C),
            new("last_value", "bigint", Nullable: false),
            new("updated_at", "timestamptz", Nullable: false, Default: "now()"),
        ],
        [Tenant, "entity_id", "member", "scope"], [], [],
        [new(PgNames.Of("ck", NumberSequenceTable, "last_value"), "\"last_value\" >= 0")],
        [],
        AppPrivileges: "SELECT, INSERT, UPDATE");

    /// <summary>
    /// A tenant's branding tokens (one row per tenant; null = application default). The CHECK constraints repeat the server validation
    /// (<c>BrandingRules</c>) as defence in depth: tokens only, never CSS or URLs. <c>version</c> backs <c>If-Match</c> and the ETag.
    /// </summary>
    public static readonly PgTable Branding = new(
        BrandingEntity, Schema, BrandingTable,
        [
            new(Tenant, "uuid", Nullable: false),
            new("app_name", "text", Nullable: true, Collation: C),
            new("primary_color", "text", Nullable: true, Collation: C),
            new("radius", "text", Nullable: true, Collation: C),
            new("font", "text", Nullable: true, Collation: C),
            new("theme", "text", Nullable: true, Collation: C),
            new("version", "bigint", Nullable: false, Default: "1"),
            new("updated_at", "timestamptz", Nullable: false, Default: "now()"),
            new("updated_by", "uuid", Nullable: false),
        ],
        [Tenant], [], [],
        [
            new(PgNames.Of("ck", BrandingTable, "app_name"), "char_length(\"app_name\") BETWEEN 1 AND 60"),
            new(PgNames.Of("ck", BrandingTable, "primary_color"), "\"primary_color\" ~ '^#[0-9a-f]{6}$'"),
            new(PgNames.Of("ck", BrandingTable, "radius"), "\"radius\" IN ('xs', 'sm', 'md', 'lg', 'xl')"),
            new(PgNames.Of("ck", BrandingTable, "font"), "\"font\" ~ '^[a-z][a-z0-9-]{0,39}$'"),
            new(PgNames.Of("ck", BrandingTable, "theme"), "\"theme\" ~ '^[a-z][a-z0-9-]{0,39}$'"),
        ],
        []);

    /// <summary>
    /// Branding images (logo light / dark, favicon) of a tenant: sniffed raster bytes (PNG, JPEG, WebP — never SVG), at most 1 MiB here
    /// (the host limit <c>Keel:Branding:MaxImageBytes</c> is lower). Deleting the tenant's branding row removes them (cascade).
    /// </summary>
    public static readonly PgTable BrandingAsset = new(
        BrandingAssetEntity, Schema, BrandingAssetTable,
        [
            new(Tenant, "uuid", Nullable: false),
            new("slot", "text", Nullable: false, Collation: C),
            new("content_type", "text", Nullable: false, Collation: C),
            new("data", "bytea", Nullable: false),
            new("sha256", "bytea", Nullable: false),
            new("updated_at", "timestamptz", Nullable: false, Default: "now()"),
        ],
        [Tenant, "slot"],
        [new(PgNames.Of("fk", BrandingAssetTable, "branding"), [Tenant], Schema, BrandingTable, [Tenant], PgForeignKey.Cascade)],
        [],
        [
            new(PgNames.Of("ck", BrandingAssetTable, "slot"), "\"slot\" IN ('logoLight', 'logoDark', 'favicon')"),
            new(PgNames.Of("ck", BrandingAssetTable, "content_type"), "\"content_type\" IN ('image/png', 'image/jpeg', 'image/webp')"),
            new(PgNames.Of("ck", BrandingAssetTable, "data"), "octet_length(\"data\") BETWEEN 1 AND 1048576"),
        ],
        []);

    /// <summary>
    /// CSV/XLSX import jobs (the uploaded bytes live in the blob store under <c>{tenant}/{id}</c>). Bound to their uploader: every query
    /// states <c>created_by</c> (no restrictive owner policy, so the system cleanup can delete). <c>status</c>: 0 uploaded, 1 previewed,
    /// 2 committing, 3 committed, 4 failed / interrupted. <c>hash</c> binds a commit to the previewed file, mapping and options.
    /// </summary>
    public static readonly PgTable ImportJob = new(
        ImportJobEntity, Schema, ImportJobTable,
        [
            new(Tenant, "uuid", Nullable: false),
            new("id", "uuid", Nullable: false, Default: "uuidv7()"),
            new("created_by", "uuid", Nullable: false),
            new("entity_id", "text", Nullable: false, Collation: C),
            new("file_name", "text", Nullable: false, Collation: C),
            new("format", "smallint", Nullable: false),
            new("size", "bigint", Nullable: false),
            new("sha256", "bytea", Nullable: false),
            new("parse", "jsonb", Nullable: false),
            new("status", "smallint", Nullable: false, Default: "0"),
            new("previews", "integer", Nullable: false, Default: "0"),
            new("hash", "text", Nullable: true, Collation: C),
            new("previewed_at", "timestamptz", Nullable: true),
            new("report", "jsonb", Nullable: true),
            new("result", "jsonb", Nullable: true),
            new("created_at", "timestamptz", Nullable: false, Default: "now()"),
            new("expires_at", "timestamptz", Nullable: false),
            new("committed_at", "timestamptz", Nullable: true),
        ],
        [Tenant, "id"], [],
        [
            new(PgNames.Of("ix", ImportJobTable, "owner"), [Tenant, "created_by", "status", "expires_at"]),
        ],
        [
            new(PgNames.Of("ck", ImportJobTable, "status"), "\"status\" BETWEEN 0 AND 4"),
            new(PgNames.Of("ck", ImportJobTable, "file_name"), "char_length(\"file_name\") <= 255"),
        ],
        []);

    /// <summary>
    /// A tenant's default settings (one row per tenant): <c>entries</c> is a JSON object of validated setting values, <c>locked</c> a JSON
    /// array of keys users may not override. Written only through <c>SettingsRules</c>; the CHECKs bound the shape and size as defence in
    /// depth. <c>version</c> backs <c>If-Match</c>.
    /// </summary>
    public static readonly PgTable TenantSettings = new(
        TenantSettingsEntity, Schema, TenantSettingsTable,
        [
            new(Tenant, "uuid", Nullable: false),
            new("entries", "jsonb", Nullable: false, Default: "'{}'::jsonb"),
            new("locked", "jsonb", Nullable: false, Default: "'[]'::jsonb"),
            new("version", "bigint", Nullable: false, Default: "1"),
            new("updated_at", "timestamptz", Nullable: false, Default: "now()"),
            new("updated_by", "uuid", Nullable: false),
        ],
        [Tenant], [], [],
        [
            new(PgNames.Of("ck", TenantSettingsTable, "entries"), "jsonb_typeof(\"entries\") = 'object' AND octet_length(\"entries\"::text) <= 16384"),
            new(PgNames.Of("ck", TenantSettingsTable, "locked"), "jsonb_typeof(\"locked\") = 'array' AND octet_length(\"locked\"::text) <= 16384"),
        ],
        []);

    /// <summary>
    /// A user's preferences (one row per tenant and user): visible to that user only (RESTRICTIVE owner policy on <c>user_id</c> on top of
    /// the tenant policy), and every query also states the user.
    /// </summary>
    public static readonly PgTable UserSettings = new(
        UserSettingsEntity, Schema, UserSettingsTable,
        [
            new(Tenant, "uuid", Nullable: false),
            new("user_id", "uuid", Nullable: false),
            new("entries", "jsonb", Nullable: false, Default: "'{}'::jsonb"),
            new("version", "bigint", Nullable: false, Default: "1"),
            new("updated_at", "timestamptz", Nullable: false, Default: "now()"),
        ],
        [Tenant, "user_id"], [], [],
        [new(PgNames.Of("ck", UserSettingsTable, "entries"), "jsonb_typeof(\"entries\") = 'object' AND octet_length(\"entries\"::text) <= 16384")],
        [],
        OwnerColumn: "user_id");

    /// <summary>
    /// The zone of a user's last browser (one row per tenant and user; owner policy like <see cref="UserSettings"/>): written only when it
    /// changes, read for work done on the user's behalf without a browser (reports, notifications, jobs).
    /// </summary>
    public static readonly PgTable UserDevice = new(
        UserDeviceEntity, Schema, UserDeviceTable,
        [
            new(Tenant, "uuid", Nullable: false),
            new("user_id", "uuid", Nullable: false),
            new("time_zone", "text", Nullable: false, Collation: C),
            new("updated_at", "timestamptz", Nullable: false, Default: "now()"),
        ],
        [Tenant, "user_id"], [], [],
        [new(PgNames.Of("ck", UserDeviceTable, "time_zone"), "char_length(\"time_zone\") BETWEEN 1 AND 64")],
        [],
        OwnerColumn: "user_id");

    /// <summary>
    /// Attachments of objects of <c>[Attachments]</c> entities: one row per attached file (<c>id</c> = the <c>keel.file</c> id, which holds
    /// the name, sniffed type, size and hash; the file row is attached to (entity, owner, <c>$attachments</c>)). The uploader's name is
    /// kept as written (like the audit log). Removing an attachment deletes the row and detaches the file (removed after the grace period).
    /// </summary>
    public static readonly PgTable Attachment = new(
        AttachmentEntity, Schema, AttachmentTable,
        [
            new(Tenant, "uuid", Nullable: false),
            new("id", "uuid", Nullable: false),
            new("entity_id", "text", Nullable: false, Collation: C),
            new("owner_id", "uuid", Nullable: false),
            new("created_at", "timestamptz", Nullable: false, Default: "now()"),
            new("created_by", "uuid", Nullable: false),
            new("created_by_name", "text", Nullable: false, Collation: C),
        ],
        [Tenant, "id"],
        [new(PgNames.Of("fk", AttachmentTable, "file"), [Tenant, "id"], Schema, FileTable, [Tenant, "id"])],
        [new(PgNames.Of("ix", AttachmentTable, "owner"), [Tenant, "entity_id", "owner_id", "created_at"])],
        [new(PgNames.Of("ck", AttachmentTable, "created_by_name"), "char_length(\"created_by_name\") <= 200")],
        []);

    public static IReadOnlyList<PgTable> All { get; } = [ModelDifference, ViewVariant, AuditLog, AuditHead, Outbox, File, NumberSequence, Branding, BrandingAsset, ImportJob, TenantSettings, UserSettings, UserDevice, Attachment,
        PgUserTables.Users, PgUserTables.Tenants, PgAlarmTables.Alarm, PgAlarmTables.AlarmEvent, PgAlarmTables.AlarmRuleState, PgAlarmTables.AlarmSeen,
        PgObjectSetTables.ObjectSet, PgWorkCalendarTables.WorkCalendar,
        PgScheduleTables.Schedule, PgScheduleTables.Notification, PgDashboardTables.Dashboard, PgDashboardTables.Version];
}
