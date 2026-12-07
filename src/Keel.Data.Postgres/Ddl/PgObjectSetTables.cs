namespace Keel.Data.Postgres.Ddl;

/// <summary>
/// Stored object sets (part of <see cref="PgSystemTables.All"/>): <c>keel.object_set</c>, one row per named set with the standard tenant
/// policy. <c>scope</c> 1 = personal (visible to <c>owner_id</c> only: every query states the owner, and the RESTRICTIVE owner policy
/// enforces it in the database), 2 = shared with the tenant (the owner policy lets every user of the tenant read and write it; who may
/// write shared sets is checked by the API).
/// <c>scope_owner</c> is the owner for personal sets and the nil uuid for shared ones, so names are unique per tenant among shared sets
/// and per user among personal ones. <c>definition</c> is the validated JSON (criteria, traversal, sort, captions); the CHECKs bound its
/// shape and size as defence in depth.
/// </summary>
public static class PgObjectSetTables
{
    public const string ObjectSetEntity = "Keel.ObjectSet", ObjectSetTable = "object_set";

    private const string Tenant = PgSchemaBuilder.TenantColumn;
    private const string C = PgSchemaBuilder.TextCollation;

    public static readonly PgTable ObjectSet = new(
        ObjectSetEntity, PgSystemTables.Schema, ObjectSetTable,
        [
            new(Tenant, "uuid", Nullable: false),
            new("id", "uuid", Nullable: false, Default: "uuidv7()"),
            new("name", "text", Nullable: false, Collation: C),
            new("scope", "smallint", Nullable: false),
            new("scope_owner", "uuid", Nullable: false),
            new("owner_id", "uuid", Nullable: false),
            new("owner_name", "text", Nullable: false, Collation: C),
            new("entity_id", "text", Nullable: false, Collation: C),
            new("caption", "text", Nullable: false, Collation: C),
            new("definition", "jsonb", Nullable: false),
            new("version", "bigint", Nullable: false, Default: "1"),
            new("created_at", "timestamptz", Nullable: false, Default: "now()"),
            new("updated_at", "timestamptz", Nullable: false, Default: "now()"),
            new("updated_by", "uuid", Nullable: false),
        ],
        [Tenant, "id"], [],
        [new(PgNames.Of("uq", ObjectSetTable, "scope_name"), [Tenant, "scope_owner", "name"], Unique: true)],
        [
            new(PgNames.Of("ck", ObjectSetTable, "scope"),
                "(\"scope\" = 1 AND \"scope_owner\" = \"owner_id\") OR (\"scope\" = 2 AND \"scope_owner\" = '00000000-0000-0000-0000-000000000000'::uuid)"),
            new(PgNames.Of("ck", ObjectSetTable, "name"), "char_length(\"name\") BETWEEN 1 AND 80"),
            new(PgNames.Of("ck", ObjectSetTable, "caption"), "char_length(\"caption\") BETWEEN 1 AND 200"),
            new(PgNames.Of("ck", ObjectSetTable, "owner_name"), "char_length(\"owner_name\") <= 200"),
            new(PgNames.Of("ck", ObjectSetTable, "definition"),
                "jsonb_typeof(\"definition\") = 'object' AND octet_length(\"definition\"::text) <= 32768"),
        ],
        [],
        OwnerColumn: "owner_id",
        OwnerShared: "\"scope\" = 2");
}
