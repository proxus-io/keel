namespace Keel.Data.Postgres.Ddl;

/// <summary>
/// Work calendars (part of <see cref="PgSystemTables.All"/>): <c>keel.work_calendar</c>, one row per named calendar of a tenant with the
/// standard tenant policy. <c>definition</c> is the validated JSON of <see cref="Keel.Runtime.Time.WorkCalendarJson"/> (production-day
/// start, weekly shift pattern, holidays); the CHECKs bound name, caption and size as defence in depth.
/// </summary>
public static class PgWorkCalendarTables
{
    public const string CalendarEntity = "Keel.WorkCalendar", CalendarTable = "work_calendar";

    private const string Tenant = PgSchemaBuilder.TenantColumn;
    private const string C = PgSchemaBuilder.TextCollation;

    public static readonly PgTable WorkCalendar = new(
        CalendarEntity, PgSystemTables.Schema, CalendarTable,
        [
            new(Tenant, "uuid", Nullable: false),
            new("id", "uuid", Nullable: false, Default: "uuidv7()"),
            new("name", "text", Nullable: false, Collation: C),
            new("caption", "text", Nullable: false, Collation: C),
            new("definition", "jsonb", Nullable: false),
            new("version", "bigint", Nullable: false, Default: "1"),
            new("created_at", "timestamptz", Nullable: false, Default: "now()"),
            new("updated_at", "timestamptz", Nullable: false, Default: "now()"),
            new("updated_by", "uuid", Nullable: false),
        ],
        [Tenant, "id"], [],
        [new(PgNames.Of("uq", CalendarTable, "name"), [Tenant, "name"], Unique: true)],
        [
            new(PgNames.Of("ck", CalendarTable, "name"), "char_length(\"name\") BETWEEN 1 AND 64"),
            new(PgNames.Of("ck", CalendarTable, "caption"), "char_length(\"caption\") BETWEEN 1 AND 200"),
            new(PgNames.Of("ck", CalendarTable, "definition"),
                "jsonb_typeof(\"definition\") = 'object' AND octet_length(\"definition\"::text) <= 32768"),
        ],
        []);
}
