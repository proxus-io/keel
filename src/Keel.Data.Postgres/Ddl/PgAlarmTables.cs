namespace Keel.Data.Postgres.Ddl;

/// <summary>
/// The alarm engine's tables (part of <see cref="PgSystemTables.All"/>), all with the standard tenant policy:
/// <list type="bullet">
/// <item><c>keel.alarm</c>: alarm instances. <c>open_key</c> holds the scope object id while the instance is open and NULL once closed, so
/// the unique index <c>(tenant_id, rule_id, open_key)</c> allows at most one open instance per rule and scope object (NULLs are distinct).
/// The application role may read, insert and update — never delete (instances are history).</item>
/// <item><c>keel.alarm_event</c>: the append-only timeline of every instance (raise, acknowledge, clear, shelve, comment, close).</item>
/// <item><c>keel.alarm_rule_state</c>: the evaluator's watermark and per-object memory of each rule.</item>
/// <item><c>keel.alarm_seen</c>: when a user last opened the notification center (unread = raised later); owner-only rows.</item>
/// </list>
/// </summary>
public static class PgAlarmTables
{
    public const string AlarmEntity = "Keel.Alarm", AlarmTable = "alarm";
    public const string AlarmEventEntity = "Keel.AlarmEvent", AlarmEventTable = "alarm_event";
    public const string AlarmRuleStateEntity = "Keel.AlarmRuleState", AlarmRuleStateTable = "alarm_rule_state";
    public const string AlarmSeenEntity = "Keel.AlarmSeen", AlarmSeenTable = "alarm_seen";

    private const string Tenant = PgSchemaBuilder.TenantColumn;
    private const string C = PgSchemaBuilder.TextCollation;

    public static readonly PgTable Alarm = new(
        AlarmEntity, PgSystemTables.Schema, AlarmTable,
        [
            new(Tenant, "uuid", Nullable: false),
            new("id", "uuid", Nullable: false, Default: "uuidv7()"),
            new("rule_id", "text", Nullable: false, Collation: C),
            new("scope_entity_id", "text", Nullable: false, Collation: C),
            new("scope_id", "uuid", Nullable: false),
            new("open_key", "uuid", Nullable: true),
            new("severity", "smallint", Nullable: false),
            new("state", "smallint", Nullable: false, Default: "0"),
            new("raised_at", "timestamptz", Nullable: false),
            new("last_raised_at", "timestamptz", Nullable: false),
            new("cleared_at", "timestamptz", Nullable: true),
            new("acked_at", "timestamptz", Nullable: true),
            new("acked_by", "uuid", Nullable: true),
            new("closed_at", "timestamptz", Nullable: true),
            new("shelved_until", "timestamptz", Nullable: true),
            new("occurrences", "integer", Nullable: false, Default: "1"),
            new("value", "double precision", Nullable: true),
            new("scope_name", "text", Nullable: true, Collation: C),
            new("message_values", "jsonb", Nullable: true),
            new("version", "bigint", Nullable: false, Default: "1"),
            new("updated_at", "timestamptz", Nullable: false, Default: "now()"),
        ],
        [Tenant, "id"], [],
        [
            new(PgNames.Of("uq", AlarmTable, "open"), [Tenant, "rule_id", "open_key"], Unique: true),
            new(PgNames.Of("ix", AlarmTable, "state"), [Tenant, "state", "last_raised_at"]),
            new(PgNames.Of("ix", AlarmTable, "scope"), [Tenant, "scope_entity_id", "scope_id", "last_raised_at"]),
        ],
        [
            new(PgNames.Of("ck", AlarmTable, "state"), "\"state\" BETWEEN 0 AND 3"),
            new(PgNames.Of("ck", AlarmTable, "severity"), "\"severity\" BETWEEN 0 AND 2"),
            new(PgNames.Of("ck", AlarmTable, "open_key"), "(\"state\" = 3) = (\"open_key\" IS NULL)"),
            new(PgNames.Of("ck", AlarmTable, "occurrences"), "\"occurrences\" >= 1"),
            new(PgNames.Of("ck", AlarmTable, "scope_name"), "char_length(\"scope_name\") <= 200"),
            new(PgNames.Of("ck", AlarmTable, "message_values"), "jsonb_typeof(\"message_values\") = 'object' AND octet_length(\"message_values\"::text) <= 8192"),
        ],
        [],
        AppPrivileges: "SELECT, INSERT, UPDATE");

    public static readonly PgTable AlarmEvent = new(
        AlarmEventEntity, PgSystemTables.Schema, AlarmEventTable,
        [
            new(Tenant, "uuid", Nullable: false),
            new("id", "uuid", Nullable: false, Default: "uuidv7()"),
            new("alarm_id", "uuid", Nullable: false),
            new("at", "timestamptz", Nullable: false),
            new("kind", "smallint", Nullable: false),
            new("user_id", "uuid", Nullable: true),
            new("user_name", "text", Nullable: true, Collation: C),
            new("comment", "text", Nullable: true, Collation: C),
            new("value", "double precision", Nullable: true),
            new("shelved_until", "timestamptz", Nullable: true),
        ],
        [Tenant, "id"],
        [new(PgNames.Of("fk", AlarmEventTable, "alarm"), [Tenant, "alarm_id"], PgSystemTables.Schema, AlarmTable, [Tenant, "id"])],
        [new(PgNames.Of("ix", AlarmEventTable, "alarm"), [Tenant, "alarm_id", "at"])],
        [
            new(PgNames.Of("ck", AlarmEventTable, "kind"), "\"kind\" BETWEEN 0 AND 7"),
            new(PgNames.Of("ck", AlarmEventTable, "comment"), "char_length(\"comment\") <= 1000"),
            new(PgNames.Of("ck", AlarmEventTable, "user_name"), "char_length(\"user_name\") <= 200"),
        ],
        [],
        AppPrivileges: "SELECT, INSERT");

    public static readonly PgTable AlarmRuleState = new(
        AlarmRuleStateEntity, PgSystemTables.Schema, AlarmRuleStateTable,
        [
            new(Tenant, "uuid", Nullable: false),
            new("rule_id", "text", Nullable: false, Collation: C),
            new("watermark", "timestamptz", Nullable: true),
            new("state", "jsonb", Nullable: false, Default: "'{}'::jsonb"),
            new("updated_at", "timestamptz", Nullable: false, Default: "now()"),
        ],
        [Tenant, "rule_id"], [], [],
        [new(PgNames.Of("ck", AlarmRuleStateTable, "state"), "jsonb_typeof(\"state\") = 'object' AND octet_length(\"state\"::text) <= 4194304")],
        [],
        AppPrivileges: "SELECT, INSERT, UPDATE");

    public static readonly PgTable AlarmSeen = new(
        AlarmSeenEntity, PgSystemTables.Schema, AlarmSeenTable,
        [
            new(Tenant, "uuid", Nullable: false),
            new("user_id", "uuid", Nullable: false),
            new("seen_at", "timestamptz", Nullable: false),
        ],
        [Tenant, "user_id"], [], [], [], [],
        OwnerColumn: "user_id",
        AppPrivileges: "SELECT, INSERT, UPDATE");
}
