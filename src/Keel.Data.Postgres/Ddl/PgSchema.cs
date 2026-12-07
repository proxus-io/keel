using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Keel.Metadata;
using Keel.Runtime.Sql;

namespace Keel.Data.Postgres.Ddl;

/// <summary>
/// Deterministic relational snapshot of the PostgreSQL part of a model (written to <c>db/snapshot.json</c>).
/// Migrations diff the previous snapshot against the current one; the full DDL is the diff from <see cref="Empty"/>.
/// </summary>
public sealed record PgSnapshot(int Version, IReadOnlyList<string> Schemas, IReadOnlyList<PgTable> Tables)
{
    public const int CurrentVersion = 1;
    public static readonly PgSnapshot Empty = new(CurrentVersion, [], []);

    public PgTable? FindTable(string entityId) => Tables.FirstOrDefault(t => t.Entity == entityId);
}

/// <summary>
/// A table. <see cref="Entity"/> (stable id) identifies it across snapshots; <see cref="RenamedFrom"/> lists old class names.
/// <see cref="OwnerColumn"/> (system tables only) adds a RESTRICTIVE row-level policy: rows are visible to their owner only.
/// System tables may also be partitioned (<see cref="PartitionBy"/>, e.g. <c>RANGE ("at")</c>: the migration creates a DEFAULT
/// partition), narrow the application role's privileges (<see cref="AppPrivileges"/>, e.g. append-only <c>SELECT, INSERT</c>) and add
/// permissive policies (<see cref="Policies"/>) and grants (<see cref="Grants"/>) for other roles (the outbox dispatcher).
/// <see cref="TreeParent"/>: the parent column of a tree entity (<c>[Hierarchy]</c>, path column <c>tree_path</c>); a migration that adds
/// the path to an existing table back-fills it from this column. <see cref="OwnerBypass"/>: a SQL condition under which the owner policy
/// lets every row of the tenant through (a transaction-local flag set only by framework code, e.g. the schedule runner).
/// </summary>
public sealed record PgTable(
    string Entity,
    string Schema,
    string Name,
    IReadOnlyList<PgColumn> Columns,
    IReadOnlyList<string> PrimaryKey,
    IReadOnlyList<PgForeignKey> ForeignKeys,
    IReadOnlyList<PgIndex> Indexes,
    IReadOnlyList<PgCheck> Checks,
    IReadOnlyList<string> RenamedFrom,
    string? OwnerColumn = null,
    string? PartitionBy = null,
    string AppPrivileges = PgTable.DefaultAppPrivileges,
    IReadOnlyList<PgPolicy>? Policies = null,
    IReadOnlyList<PgGrant>? Grants = null,
    string? TreeParent = null,
    string? OwnerBypass = null)
{
    public const string DefaultAppPrivileges = "SELECT, INSERT, UPDATE, DELETE";

    public PgColumn? FindColumn(string name) => Columns.FirstOrDefault(c => c.Name == name);

    public IReadOnlyList<PgPolicy> ExtraPolicies => Policies ?? [];
    public IReadOnlyList<PgGrant> ExtraGrants => Grants ?? [];

    /// <summary>Same privileges, policies and grants (the differ re-emits security otherwise).</summary>
    public bool SameSecurity(PgTable other) =>
        AppPrivileges == other.AppPrivileges && ExtraPolicies.SequenceEqual(other.ExtraPolicies) && ExtraGrants.SequenceEqual(other.ExtraGrants);
}

/// <summary>An extra permissive row-level policy for <see cref="Role"/> (<c>USING</c> / <c>WITH CHECK</c> SQL expressions).</summary>
public sealed record PgPolicy(string Name, string Role, string Using, string? Check);

/// <summary>Extra table privileges for another role.</summary>
public sealed record PgGrant(string Role, string Privileges);

/// <summary>A column. <see cref="Member"/> is the model member name (null for <c>tenant_id</c>); <see cref="Collation"/> only for text.</summary>
public sealed record PgColumn(
    string Name,
    string Type,
    bool Nullable,
    string? Default = null,
    string? Collation = null,
    string? Member = null,
    IReadOnlyList<string>? RenamedFrom = null);

/// <summary>A composite foreign key. <see cref="OnDelete"/>: null (NO ACTION: restrict), <c>"cascade"</c> or <c>"setNull"</c> (sets only the
/// last column: <c>ON DELETE SET NULL (x_id)</c>, tenant_id stays).</summary>
public sealed record PgForeignKey(string Name, IReadOnlyList<string> Columns, string RefSchema, string RefTable, IReadOnlyList<string> RefColumns,
    string? OnDelete = null)
{
    public const string Cascade = "cascade", SetNull = "setNull";
}

/// <summary>An index; <see cref="Unique"/> for [Unique] keys (<c>uq_*</c>, always led by <c>tenant_id</c>: uniqueness is per tenant).</summary>
public sealed record PgIndex(string Name, IReadOnlyList<string> Columns, bool Unique = false)
{
    public bool SameAs(PgIndex other) => Name == other.Name && Unique == other.Unique && Columns.SequenceEqual(other.Columns);
}

public sealed record PgCheck(string Name, string Expression);

/// <summary>Builds the <see cref="PgSnapshot"/> of every <see cref="EntityKind.Entity"/> in a registry.</summary>
public static class PgSchemaBuilder
{
    public const string TenantColumn = "tenant_id";
    /// <summary>Text columns use the "C" collation so ordering and equality match the in-memory evaluator (ordinal).</summary>
    public const string TextCollation = "C";

    public static PgSnapshot Build(ModelRegistry registry)
    {
        var entities = registry.Entities.Where(e => e.Kind == EntityKind.Entity).OrderBy(e => e.Id, StringComparer.Ordinal).ToList();
        var tables = entities.Select(e => Table(registry, e)).ToList();
        tables.AddRange(entities.SelectMany(e => e.Collections.Where(c => c.Link is not null).Select(c => LinkTable(registry, e, c))));
        tables.AddRange(PgSystemTables.All);
        tables.Sort((a, b) => string.CompareOrdinal(a.Entity, b.Entity));
        var schemas = tables.Select(t => t.Schema).Distinct().Order(StringComparer.Ordinal).ToList();
        return new PgSnapshot(PgSnapshot.CurrentVersion, schemas, tables);
    }

    private static PgTable Table(ModelRegistry registry, EntityDescriptor e)
    {
        var key = e.Key ?? throw new InvalidOperationException($"Entity '{e.Id}' has no key.");
        var columns = new List<PgColumn> { new(TenantColumn, "uuid", Nullable: false) };
        var foreignKeys = new List<PgForeignKey>();
        var indexes = new List<PgIndex>();
        var checks = new List<PgCheck>();
        foreach (var m in e.Members)
        {
            columns.Add(new PgColumn(m.Column, ColumnType(m), m.IsNullable, Default(m),
                m.DataType == DataType.String ? TextCollation : null, m.Name, m.RenamedFrom.Count > 0 ? m.RenamedFrom : null));
            if (m.DataType == DataType.Enum && m.EnumValues.Count > 0)
            {
                var values = string.Join(", ", m.EnumValues.Select(v => v.Value.ToString(CultureInfo.InvariantCulture)));
                checks.Add(new PgCheck(PgNames.Of("ck", e.Table, m.Column), $"{Q(m.Column)} IN ({values})"));
            }
            if (m.ReferenceEntityId is { } targetId)
            {
                var target = registry.Get(targetId);
                var targetKey = target.Key ?? throw new InvalidOperationException($"Reference target '{targetId}' has no key.");
                // Restrict stays NO ACTION. Cascade / set null are executed by the session (logic + permissions per object); the
                // database action is defense in depth and only ever meets rows the session already handled (owner row locked).
                var onDelete = m.OnDelete switch
                {
                    DeleteBehavior.Cascade => PgForeignKey.Cascade,
                    DeleteBehavior.SetNull => PgForeignKey.SetNull,
                    _ => null,
                };
                foreignKeys.Add(new PgForeignKey(PgNames.Of("fk", e.Table, m.Column), [TenantColumn, m.Column],
                    target.Schema, target.Table, [TenantColumn, targetKey.Column], onDelete));
                indexes.Add(new PgIndex(PgNames.Of("ix", e.Table, m.Column), [TenantColumn, m.Column]));
            }
            if (m.File is not null)
            {
                // Restrict: a referenced keel.file row cannot be deleted (protects attached files from cleanup bugs).
                foreignKeys.Add(new PgForeignKey(PgNames.Of("fk", e.Table, m.Column), [TenantColumn, m.Column],
                    PgSystemTables.Schema, PgSystemTables.FileTable, [TenantColumn, "id"]));
                indexes.Add(new PgIndex(PgNames.Of("ix", e.Table, m.Column), [TenantColumn, m.Column]));
            }
        }
        if (e.Hierarchy is not null)
        {
            // Tree path (materialized, maintained by the session): '' until the session sets it; range scans over (tenant_id, tree_path).
            columns.Add(new PgColumn(HierarchyDescriptor.PathColumn, "text", Nullable: false, Default: "''", Collation: TextCollation));
            indexes.Add(new PgIndex(PgNames.Of("ixt", e.Table, HierarchyDescriptor.PathColumn), [TenantColumn, HierarchyDescriptor.PathColumn]));
        }
        if (DisplayIndex(e) is { } display) indexes.Add(display);
        foreach (var u in e.UniqueKeys)
        {
            var columns2 = u.Members.Select(n => e.FindMember(n)!.Column).ToList();
            var suffix = u.Members.Count == 1 ? columns2[0] : u.Name.ToLowerInvariant();
            indexes.Add(new PgIndex(PgNames.Of("uq", e.Table, suffix), [TenantColumn, .. columns2], Unique: true));
        }
        return new PgTable(e.Id, e.Schema, e.Table, columns, [TenantColumn, key.Column], foreignKeys, indexes, checks, e.RenamedFrom,
            TreeParent: e.HierarchyParent?.Column);
    }

    /// <summary>
    /// The hidden link table of a many-to-many collection (identified by the collection id): <c>(tenant_id, owner, target)</c>, all
    /// primary key, foreign keys to both sides with ON DELETE CASCADE (a link never outlives either object), an index for the reverse
    /// direction, and the same row-level security as entity tables.
    /// </summary>
    private static PgTable LinkTable(ModelRegistry registry, EntityDescriptor owner, CollectionDescriptor c)
    {
        var link = c.Link!;
        var target = registry.Get(c.ElementEntityId);
        var ownerKey = owner.Key ?? throw new InvalidOperationException($"Entity '{owner.Id}' has no key.");
        var targetKey = target.Key ?? throw new InvalidOperationException($"Entity '{target.Id}' has no key.");
        List<PgColumn> columns =
        [
            new(TenantColumn, "uuid", Nullable: false),
            new(link.OwnerColumn, "uuid", Nullable: false),
            new(link.TargetColumn, "uuid", Nullable: false),
        ];
        List<PgForeignKey> foreignKeys =
        [
            new(PgNames.Of("fk", link.Table, link.OwnerColumn), [TenantColumn, link.OwnerColumn], owner.Schema, owner.Table,
                [TenantColumn, ownerKey.Column], PgForeignKey.Cascade),
            new(PgNames.Of("fk", link.Table, link.TargetColumn), [TenantColumn, link.TargetColumn], target.Schema, target.Table,
                [TenantColumn, targetKey.Column], PgForeignKey.Cascade),
        ];
        List<PgIndex> indexes = [new(PgNames.Of("ix", link.Table, link.TargetColumn), [TenantColumn, link.TargetColumn])];
        return new PgTable(c.Id, link.Schema, link.Table, columns, [TenantColumn, link.OwnerColumn, link.TargetColumn], foreignKeys,
            indexes, [], []);
    }

    /// <summary>
    /// <c>ixd_{table}_{display}</c> on <c>(tenant_id, display, key)</c>: every lookup (reference editors) runs
    /// <c>ORDER BY display, key LIMIT n</c>, optionally with a substring filter on the display member, so without it each lookup
    /// sorts the tenant's whole table (bench/RESULTS.md: 1M rows, opening a lookup 58 ms → 0.04 ms). Other sortable members
    /// are deliberately not indexed automatically. Null when the display member is the key (the primary key covers it).
    /// </summary>
    public static PgIndex? DisplayIndex(EntityDescriptor e)
    {
        var key = e.Key;
        var display = e.Display;
        if (key is null || display.IsKey) return null;
        return new PgIndex(PgNames.Of("ixd", e.Table, display.Column), [TenantColumn, display.Column, key.Column]);
    }

    /// <summary>PostgreSQL type of a member (varchar(n) for strings with a maximum length).</summary>
    public static string ColumnType(MemberDescriptor m) => PostgresDialect.Instance.ColumnType(m);

    /// <summary>
    /// Database defaults: <c>uuidv7()</c> for the key; ReadOnly non-nullable members (assigned by server code) get a neutral
    /// default so generic inserts succeed (<c>now()</c>, 0, false, '' or CURRENT_DATE). Keel connections run with <c>TimeZone=UTC</c>
    /// (<see cref="KeelPostgresDataSource"/>), so CURRENT_DATE is the UTC date: a neutral placeholder the server code overwrites, never a
    /// business day.
    /// </summary>
    private static string? Default(MemberDescriptor m)
    {
        if (m.IsKey) return "uuidv7()";
        // An auto-numbered member is always assigned by the session: no neutral default that a raw insert could leave behind.
        if (!m.ReadOnly || m.IsNullable || m.AutoNumber is not null) return null;
        return m.DataType switch
        {
            DataType.DateTime => "now()",
            DataType.Date => "CURRENT_DATE",
            DataType.String => "''",
            DataType.Boolean => "false",
            DataType.Int32 or DataType.Int64 or DataType.Decimal or DataType.Double => "0",
            DataType.Enum => m.EnumValues.Count > 0 ? m.EnumValues[0].Value.ToString(CultureInfo.InvariantCulture) : "0",
            _ => null,
        };
    }

    internal static string Q(string identifier) => PostgresDialect.Instance.Quote(identifier);
}

/// <summary>Deterministic object names within PostgreSQL's 63-byte identifier limit.</summary>
public static class PgNames
{
    public const int MaxLength = 63;

    /// <summary><c>{prefix}_{table}_{column}</c>; names over 63 characters are cut and suffixed with a stable hash.</summary>
    public static string Of(string prefix, string table, string? column = null)
    {
        var name = column is null ? $"{prefix}_{table}" : $"{prefix}_{table}_{column}";
        if (name.Length <= MaxLength) return name;
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..8];
        return name[..(MaxLength - 9)] + "_" + hash;
    }
}
