namespace Keel.Data.Postgres.Ddl;

/// <summary>
/// The user directory and the tenant registry (<c>keel.users</c>, <c>keel.tenants</c>), part of <see cref="PgSystemTables.All"/>. Rows are
/// created from validated tokens only (first seen), roles are code-defined names assigned by user administrators, and both tables carry the
/// standard tenant policy. The system operator lists tenants across the tenant boundary through the extra read-only policy
/// <see cref="OperatorPolicy"/> (transaction-local <c>app.operator = 'on'</c>, set only by the operator endpoints; WITH CHECK false, so the
/// flag never allows a write). Operator changes of a tenant run in that tenant's own context.
/// </summary>
public static class PgUserTables
{
    public const string UserEntity = "Keel.User", UserTable = "users";
    public const string TenantEntity = "Keel.Tenant", TenantTable = "tenants";
    public const string OperatorPolicy = "keel_operator_read";

    /// <summary>The operator flag (unset ⇒ NULL ⇒ the policy grants nothing).</summary>
    public const string OperatorSetting = "current_setting('app.operator', true) = 'on'";

    private const string Tenant = PgSchemaBuilder.TenantColumn;
    private const string C = PgSchemaBuilder.TextCollation;

    private static PgPolicy Operator() => new(OperatorPolicy, PostgresDdl.AppRole, OperatorSetting, "false");

    /// <summary>
    /// One row per (tenant, user) seen with a valid token: display name and email from the token (when present), the last seen token roles,
    /// the database-assigned roles (a JSON array of code-defined role names), the active flag and first / last seen. <c>version</c> backs
    /// <c>If-Match</c> of role and status changes.
    /// </summary>
    public static readonly PgTable Users = new(
        UserEntity, PgSystemTables.Schema, UserTable,
        [
            new(Tenant, "uuid", Nullable: false),
            new("user_id", "uuid", Nullable: false),
            new("display_name", "text", Nullable: true, Collation: C),
            new("email", "text", Nullable: true, Collation: C),
            new("token_roles", "jsonb", Nullable: false, Default: "'[]'::jsonb"),
            new("roles", "jsonb", Nullable: false, Default: "'[]'::jsonb"),
            new("active", "boolean", Nullable: false, Default: "true"),
            new("first_seen", "timestamptz", Nullable: false, Default: "now()"),
            new("last_seen", "timestamptz", Nullable: false, Default: "now()"),
            new("version", "bigint", Nullable: false, Default: "1"),
            new("updated_at", "timestamptz", Nullable: false, Default: "now()"),
            new("updated_by", "uuid", Nullable: true),
        ],
        [Tenant, "user_id"], [],
        [new(PgNames.Of("ix", UserTable, "name"), [Tenant, "display_name"])],
        [
            new(PgNames.Of("ck", UserTable, "display_name"), "char_length(\"display_name\") <= 200"),
            new(PgNames.Of("ck", UserTable, "email"), "char_length(\"email\") <= 254"),
            new(PgNames.Of("ck", UserTable, "token_roles"), "jsonb_typeof(\"token_roles\") = 'array' AND jsonb_array_length(\"token_roles\") <= 64"),
            new(PgNames.Of("ck", UserTable, "roles"), "jsonb_typeof(\"roles\") = 'array' AND jsonb_array_length(\"roles\") <= 64"),
        ],
        [],
        Policies: [Operator()]);

    /// <summary>One row per tenant seen with a valid token: operator-given display name, first seen, suspension.</summary>
    public static readonly PgTable Tenants = new(
        TenantEntity, PgSystemTables.Schema, TenantTable,
        [
            new(Tenant, "uuid", Nullable: false),
            new("display_name", "text", Nullable: true, Collation: C),
            new("created_at", "timestamptz", Nullable: false, Default: "now()"),
            new("suspended", "boolean", Nullable: false, Default: "false"),
            new("version", "bigint", Nullable: false, Default: "1"),
            new("updated_at", "timestamptz", Nullable: false, Default: "now()"),
            new("updated_by", "uuid", Nullable: true),
        ],
        [Tenant], [], [],
        [new(PgNames.Of("ck", TenantTable, "display_name"), "char_length(\"display_name\") BETWEEN 1 AND 100")],
        [],
        Policies: [Operator()]);
}
