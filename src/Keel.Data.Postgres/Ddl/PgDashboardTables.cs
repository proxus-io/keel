namespace Keel.Data.Postgres.Ddl;

/// <summary>
/// Runtime (user-built) dashboards (part of <see cref="PgSystemTables.All"/>):
/// <list type="bullet">
/// <item><c>keel.dashboard</c>: the current document of each dashboard (<c>doc</c>, a validated <c>keel.dashboard/v1</c> JSON object) with
/// its sharing: <c>scope</c> 1 personal, 2 roles (<c>view_roles</c>), 3 tenant; <c>edit_roles</c> may edit besides the owner. Tenant policy
/// plus the RESTRICTIVE owner policy <see cref="Visible"/>: the owner's rows, tenant-wide rows, role-scoped rows whose view or edit roles
/// overlap the transaction-local <c>app.roles</c> (the caller's role names, set only by framework code), and — for organization-settings
/// editors (<c>app.dashboard_admin = 'on'</c>) — every shared row. Another user's personal dashboard is invisible even to a raw query.</item>
/// <item><c>keel.dashboard_version</c>: immutable history (the last 100 versions per dashboard are kept). A version is visible exactly when
/// its dashboard is (the owner policy's shared condition is an <c>EXISTS</c> over <c>keel.dashboard</c>, itself under RLS).</item>
/// </list>
/// </summary>
public static class PgDashboardTables
{
    public const string DashboardEntity = "Keel.Dashboard", DashboardTable = "dashboard";
    public const string VersionEntity = "Keel.DashboardVersion", VersionTable = "dashboard_version";

    /// <summary>The caller's role names (comma-separated, transaction-local).</summary>
    public const string RolesSetting = "string_to_array(NULLIF(current_setting('app.roles', true), ''), ',')";

    /// <summary>Organization-settings editors see (and may edit) every shared dashboard of the tenant.</summary>
    public const string AdminSetting = "current_setting('app.dashboard_admin', true) = 'on'";

    /// <summary>The shared part of the owner policy of <c>keel.dashboard</c> (the owner's own rows are visible anyway).</summary>
    public const string Visible = "\"scope\" = 3 OR (\"scope\" = 2 AND (\"view_roles\" && " + RolesSetting + " OR \"edit_roles\" && " + RolesSetting +
        ")) OR (\"scope\" <> 1 AND " + AdminSetting + ")";

    private const string Tenant = PgSchemaBuilder.TenantColumn;
    private const string C = PgSchemaBuilder.TextCollation;

    public static readonly PgTable Dashboard = new(
        DashboardEntity, PgSystemTables.Schema, DashboardTable,
        [
            new(Tenant, "uuid", Nullable: false),
            new("id", "uuid", Nullable: false, Default: "uuidv7()"),
            new("owner_id", "uuid", Nullable: false),
            new("owner_name", "text", Nullable: false, Collation: C),
            new("scope", "smallint", Nullable: false, Default: "1"),
            new("view_roles", "text[]", Nullable: false, Default: "'{}'::text[]"),
            new("edit_roles", "text[]", Nullable: false, Default: "'{}'::text[]"),
            new("title", "text", Nullable: false, Collation: C),
            new("folder", "text", Nullable: false, Default: "''", Collation: C),
            new("tags", "text[]", Nullable: false, Default: "'{}'::text[]"),
            new("context_entity", "text", Nullable: true, Collation: C),
            new("doc", "jsonb", Nullable: false),
            new("version", "bigint", Nullable: false, Default: "1"),
            new("created_at", "timestamptz", Nullable: false, Default: "now()"),
            new("updated_at", "timestamptz", Nullable: false, Default: "now()"),
            new("updated_by", "uuid", Nullable: false),
            new("updated_by_name", "text", Nullable: false, Collation: C),
        ],
        [Tenant, "id"], [],
        [
            new(PgNames.Of("ix", DashboardTable, "owner"), [Tenant, "owner_id"]),
            new(PgNames.Of("ix", DashboardTable, "scope"), [Tenant, "scope"]),
        ],
        [
            new(PgNames.Of("ck", DashboardTable, "scope"), "\"scope\" IN (1, 2, 3)"),
            new(PgNames.Of("ck", DashboardTable, "title"), "char_length(\"title\") BETWEEN 1 AND 200"),
            new(PgNames.Of("ck", DashboardTable, "folder"), "char_length(\"folder\") <= 200"),
            new(PgNames.Of("ck", DashboardTable, "owner_name"), "char_length(\"owner_name\") <= 200"),
            new(PgNames.Of("ck", DashboardTable, "roles"), "cardinality(\"view_roles\") <= 50 AND cardinality(\"edit_roles\") <= 50"),
            new(PgNames.Of("ck", DashboardTable, "tags"), "cardinality(\"tags\") <= 20"),
            // The stored text form adds separators to the compact document (≤ 64 KB, checked by the server).
            new(PgNames.Of("ck", DashboardTable, "doc"), "jsonb_typeof(\"doc\") = 'object' AND octet_length(\"doc\"::text) <= 131072"),
        ],
        [],
        OwnerColumn: "owner_id",
        OwnerShared: Visible);

    public static readonly PgTable Version = new(
        VersionEntity, PgSystemTables.Schema, VersionTable,
        [
            new(Tenant, "uuid", Nullable: false),
            new("dashboard_id", "uuid", Nullable: false),
            new("version", "bigint", Nullable: false),
            new("owner_id", "uuid", Nullable: false),
            new("doc", "jsonb", Nullable: false),
            new("message", "text", Nullable: true, Collation: C),
            new("created_at", "timestamptz", Nullable: false, Default: "now()"),
            new("created_by", "uuid", Nullable: false),
            new("created_by_name", "text", Nullable: false, Collation: C),
        ],
        [Tenant, "dashboard_id", "version"],
        [new(PgNames.Of("fk", VersionTable, "dashboard"), [Tenant, "dashboard_id"], PgSystemTables.Schema, DashboardTable, [Tenant, "id"], PgForeignKey.Cascade)],
        [],
        [
            new(PgNames.Of("ck", VersionTable, "message"), "char_length(\"message\") <= 500"),
            new(PgNames.Of("ck", VersionTable, "doc"), "jsonb_typeof(\"doc\") = 'object' AND octet_length(\"doc\"::text) <= 131072"),
        ],
        [],
        AppPrivileges: "SELECT, INSERT, DELETE",
        OwnerColumn: "owner_id",
        OwnerShared: "EXISTS (SELECT 1 FROM \"keel\".\"dashboard\" d WHERE d.\"tenant_id\" = \"dashboard_version\".\"tenant_id\" AND d.\"id\" = \"dashboard_version\".\"dashboard_id\")");
}
