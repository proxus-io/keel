namespace Keel.Data.Postgres.Ddl;

/// <summary>
/// Scheduled reports, subscriptions and the notification center (part of <see cref="PgSystemTables.All"/>):
/// <list type="bullet">
/// <item><c>keel.schedule</c>: one row per schedule of a user. Tenant policy plus the RESTRICTIVE owner policy (<c>owner_id</c> =
/// <c>app.user_id</c>), which the transaction-local flag <c>app.owner_scope = 'all'</c> opens for the tenant's rows (set only by framework
/// code: administrators listing the tenant's schedules, the runner). The runner claims due rows of every tenant through the extra
/// policy <c>keel_schedule_runner</c> (transaction-local <c>app.scheduler = 'on'</c>), with <c>FOR UPDATE SKIP LOCKED</c>, so several
/// nodes never run one occurrence twice.</item>
/// <item><c>keel.notification</c>: the notification center entries of a user (owner policy on <c>user_id</c>, same bypass for the
/// runner's inserts and the retention sweep).</item>
/// </list>
/// </summary>
public static class PgScheduleTables
{
    public const string ScheduleEntity = "Keel.Schedule", ScheduleTable = "schedule";
    public const string NotificationEntity = "Keel.Notification", NotificationTable = "notification";

    /// <summary>The owner-policy bypass of framework code (administrators' tenant view, the runner).</summary>
    public const string OwnerScopeAll = "current_setting('app.owner_scope', true) = 'all'";

    /// <summary>The runner's cross-tenant flag.</summary>
    public const string SchedulerSetting = "current_setting('app.scheduler', true) = 'on'";

    private const string Tenant = PgSchemaBuilder.TenantColumn;
    private const string C = PgSchemaBuilder.TextCollation;

    public static readonly PgTable Schedule = new(
        ScheduleEntity, PgSystemTables.Schema, ScheduleTable,
        [
            new(Tenant, "uuid", Nullable: false),
            new("id", "uuid", Nullable: false, Default: "uuidv7()"),
            new("owner_id", "uuid", Nullable: false),
            new("owner_name", "text", Nullable: false, Collation: C),
            new("kind", "smallint", Nullable: false),
            new("name", "text", Nullable: false, Collation: C),
            new("enabled", "boolean", Nullable: false, Default: "true"),
            new("paused_reason", "text", Nullable: true, Collation: C),
            new("source", "jsonb", Nullable: false),
            new("format", "text", Nullable: false, Collation: C),
            new("recurrence", "jsonb", Nullable: false),
            new("recipients", "jsonb", Nullable: false, Default: "'[]'::jsonb"),
            new("email", "boolean", Nullable: false, Default: "true"),
            new("state", "jsonb", Nullable: false, Default: "'{}'::jsonb"),
            new("next_run_at", "timestamptz", Nullable: true),
            new("last_run_at", "timestamptz", Nullable: true),
            new("last_status", "smallint", Nullable: true),
            new("last_message", "text", Nullable: true, Collation: C),
            new("failures", "integer", Nullable: false, Default: "0"),
            new("version", "bigint", Nullable: false, Default: "1"),
            new("created_at", "timestamptz", Nullable: false, Default: "now()"),
            new("updated_at", "timestamptz", Nullable: false, Default: "now()"),
        ],
        [Tenant, "id"], [],
        [
            new(PgNames.Of("ix", ScheduleTable, "owner"), [Tenant, "owner_id"]),
            new(PgNames.Of("ix", ScheduleTable, "due"), ["next_run_at"]),
        ],
        [
            new(PgNames.Of("ck", ScheduleTable, "kind"), "\"kind\" IN (1, 2)"),
            new(PgNames.Of("ck", ScheduleTable, "name"), "char_length(\"name\") BETWEEN 1 AND 200"),
            new(PgNames.Of("ck", ScheduleTable, "owner_name"), "char_length(\"owner_name\") <= 200"),
            new(PgNames.Of("ck", ScheduleTable, "format"), "\"format\" IN ('csv', 'xlsx', 'html')"),
            new(PgNames.Of("ck", ScheduleTable, "source"), "jsonb_typeof(\"source\") = 'object' AND octet_length(\"source\"::text) <= 65536"),
            new(PgNames.Of("ck", ScheduleTable, "recurrence"), "jsonb_typeof(\"recurrence\") = 'object' AND octet_length(\"recurrence\"::text) <= 2048"),
            new(PgNames.Of("ck", ScheduleTable, "recipients"), "jsonb_typeof(\"recipients\") = 'array' AND jsonb_array_length(\"recipients\") <= 100"),
            new(PgNames.Of("ck", ScheduleTable, "state"), "jsonb_typeof(\"state\") = 'object' AND octet_length(\"state\"::text) <= 262144"),
            new(PgNames.Of("ck", ScheduleTable, "last_message"), "char_length(\"last_message\") <= 1000"),
        ],
        [],
        OwnerColumn: "owner_id",
        Policies: [new("keel_schedule_runner", PostgresDdl.AppRole, SchedulerSetting, SchedulerSetting)],
        OwnerShared: OwnerScopeAll);

    public static readonly PgTable Notification = new(
        NotificationEntity, PgSystemTables.Schema, NotificationTable,
        [
            new(Tenant, "uuid", Nullable: false),
            new("id", "uuid", Nullable: false, Default: "uuidv7()"),
            new("user_id", "uuid", Nullable: false),
            new("kind", "text", Nullable: false, Collation: C),
            new("title", "text", Nullable: false, Collation: C),
            new("body", "text", Nullable: false, Collation: C),
            new("schedule_id", "uuid", Nullable: true),
            new("file_id", "uuid", Nullable: true),
            new("file_name", "text", Nullable: true, Collation: C),
            new("file_size", "bigint", Nullable: true),
            new("file_type", "text", Nullable: true, Collation: C),
            new("file_expires_at", "timestamptz", Nullable: true),
            new("link_entity", "text", Nullable: true, Collation: C),
            new("link_id", "uuid", Nullable: true),
            new("created_at", "timestamptz", Nullable: false, Default: "now()"),
            new("read_at", "timestamptz", Nullable: true),
        ],
        [Tenant, "id"], [],
        [new(PgNames.Of("ix", NotificationTable, "user"), [Tenant, "user_id", "created_at"])],
        [
            new(PgNames.Of("ck", NotificationTable, "kind"), "\"kind\" IN ('report', 'alarm', 'objectSet', 'watch', 'system')"),
            new(PgNames.Of("ck", NotificationTable, "title"), "char_length(\"title\") BETWEEN 1 AND 300"),
            new(PgNames.Of("ck", NotificationTable, "body"), "char_length(\"body\") <= 20000"),
        ],
        [],
        OwnerColumn: "user_id",
        OwnerShared: OwnerScopeAll);
}
