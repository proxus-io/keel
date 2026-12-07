using System.Text;
using Keel.Data.Postgres.Migrations;
using Keel.Metadata;

namespace Keel.Data.Postgres.Ddl;

/// <summary>
/// PostgreSQL DDL. Every table gets: <c>tenant_id uuid NOT NULL</c>, typed member columns (text with COLLATE "C"),
/// <c>id uuid DEFAULT uuidv7()</c>, PRIMARY KEY (tenant_id, id), enum CHECKs, composite FKs (tenant_id, x_id) → (tenant_id, id),
/// (tenant_id, fk) indexes, ENABLE + FORCE ROW LEVEL SECURITY with policy <c>keel_tenant_isolation</c> and DML grants to
/// <see cref="AppRole"/>. Tables are owned by the migration role <see cref="OwnerRole"/>.
/// </summary>
public static class PostgresDdl
{
    public const string OwnerRole = "keel_owner";
    public const string AppRole = "keel_app";
    /// <summary>The outbox dispatcher role: reads and completes outbox rows of every tenant, and nothing else.</summary>
    public const string DispatcherRole = "keel_dispatcher";
    public const string PolicyName = "keel_tenant_isolation";
    /// <summary>NULLIF guards pooled sessions where the setting exists but was reset to '' (unset tenant ⇒ no rows, not an error).</summary>
    public const string TenantSetting = "NULLIF(current_setting('app.tenant_id', true), '')::uuid";
    public const string OwnerPolicyName = "keel_owner";
    /// <summary>The transaction-local user id (unset ⇒ NULL ⇒ no owned rows).</summary>
    public const string UserSetting = "NULLIF(current_setting('app.user_id', true), '')::uuid";

    /// <summary>The complete DDL script of the model (= the migration from an empty database).</summary>
    public static string Generate(ModelRegistry registry) => MigrationDiffer.Diff(PgSnapshot.Empty, PgSchemaBuilder.Build(registry)).ToSql();

    private static string Q(string identifier) => PgSchemaBuilder.Q(identifier);

    public static string TableName(string schema, string table) => Q(schema) + "." + Q(table);
    public static string TableName(PgTable table) => TableName(table.Schema, table.Name);

    public static IEnumerable<string> CreateSchema(string schema) =>
    [
        $"CREATE SCHEMA IF NOT EXISTS {Q(schema)}",
        $"GRANT USAGE ON SCHEMA {Q(schema)} TO {AppRole}",
    ];

    public static string ColumnDefinition(PgColumn c)
    {
        var sb = new StringBuilder(Q(c.Name)).Append(' ').Append(c.Type);
        if (c.Collation is not null) sb.Append(" COLLATE ").Append(Q(c.Collation));
        if (!c.Nullable) sb.Append(" NOT NULL");
        if (c.Default is not null) sb.Append(" DEFAULT ").Append(c.Default);
        return sb.ToString();
    }

    /// <summary>CREATE TABLE with columns, primary key and checks (foreign keys are added separately, after all tables exist).</summary>
    public static string CreateTable(PgTable t)
    {
        var sb = new StringBuilder("CREATE TABLE IF NOT EXISTS ").Append(TableName(t)).Append(" (\n");
        foreach (var c in t.Columns) sb.Append("    ").Append(ColumnDefinition(c)).Append(",\n");
        sb.Append("    CONSTRAINT ").Append(Q(PgNames.Of("pk", t.Name))).Append(" PRIMARY KEY (")
            .AppendJoin(", ", t.PrimaryKey.Select(Q)).Append(')');
        foreach (var check in t.Checks)
            sb.Append(",\n    CONSTRAINT ").Append(Q(check.Name)).Append(" CHECK (").Append(check.Expression).Append(')');
        sb.Append("\n)");
        if (t.PartitionBy is not null) sb.Append(" PARTITION BY ").Append(t.PartitionBy);
        return sb.ToString();
    }

    /// <summary>The DEFAULT partition of a partitioned table (<c>{name}_default</c>): inserts never fail for lack of a partition.</summary>
    public static string CreateDefaultPartition(PgTable t) =>
        $"CREATE TABLE IF NOT EXISTS {TableName(t.Schema, t.Name + "_default")} PARTITION OF {TableName(t)} DEFAULT";

    public static string AddCheck(PgTable t, PgCheck check) =>
        $"ALTER TABLE {TableName(t)} ADD CONSTRAINT {Q(check.Name)} CHECK ({check.Expression})";

    public static string DropConstraint(PgTable t, string name) => $"ALTER TABLE {TableName(t)} DROP CONSTRAINT IF EXISTS {Q(name)}";

    public static string AddForeignKey(PgTable t, PgForeignKey fk) =>
        $"ALTER TABLE {TableName(t)} ADD CONSTRAINT {Q(fk.Name)} FOREIGN KEY ({string.Join(", ", fk.Columns.Select(Q))}) " +
        $"REFERENCES {TableName(fk.RefSchema, fk.RefTable)} ({string.Join(", ", fk.RefColumns.Select(Q))})" + fk.OnDelete switch
        {
            null => "",
            PgForeignKey.Cascade => " ON DELETE CASCADE",
            PgForeignKey.SetNull => $" ON DELETE SET NULL ({Q(fk.Columns[^1])})",
            _ => throw new InvalidOperationException($"Unknown ON DELETE action '{fk.OnDelete}'."),
        };

    public static string CreateIndex(PgTable t, PgIndex index) =>
        $"CREATE {(index.Unique ? "UNIQUE " : "")}INDEX IF NOT EXISTS {Q(index.Name)} ON {TableName(t)} ({string.Join(", ", index.Columns.Select(Q))})";

    public static string DropIndex(string schema, string name) => $"DROP INDEX IF EXISTS {Q(schema)}.{Q(name)}";

    /// <summary>
    /// Row-level security: ENABLE + FORCE (applies to the owner too) and the tenant policy for reads and writes; tables with an
    /// <see cref="PgTable.OwnerColumn"/> also get the RESTRICTIVE <see cref="OwnerPolicyName"/> policy (owner = <c>app.user_id</c>, or
    /// <see cref="PgTable.OwnerShared"/>).
    /// </summary>
    public static IEnumerable<string> Security(PgTable t)
    {
        var table = TableName(t);
        var ownerCondition = t.OwnerColumn is null ? null
            : t.OwnerShared is null ? $"{Q(t.OwnerColumn)} = {UserSetting}" : $"({t.OwnerShared}) OR {Q(t.OwnerColumn)} = {UserSetting}";
        var owner = ownerCondition is null
            ? []
            : new[]
            {
                $"DROP POLICY IF EXISTS {OwnerPolicyName} ON {table}",
                $"CREATE POLICY {OwnerPolicyName} ON {table} AS RESTRICTIVE USING ({ownerCondition}) WITH CHECK ({ownerCondition})",
            };
        return
        [
            $"ALTER TABLE {table} ENABLE ROW LEVEL SECURITY",
            $"ALTER TABLE {table} FORCE ROW LEVEL SECURITY",
            $"DROP POLICY IF EXISTS {PolicyName} ON {table}",
            $"CREATE POLICY {PolicyName} ON {table} USING ({Q(PgSchemaBuilder.TenantColumn)} = {TenantSetting}) " +
            $"WITH CHECK ({Q(PgSchemaBuilder.TenantColumn)} = {TenantSetting})",
            .. owner,
            .. (t.AppPrivileges == PgTable.DefaultAppPrivileges ? Array.Empty<string>() : [$"REVOKE ALL ON {table} FROM {AppRole}"]),
            $"GRANT {t.AppPrivileges} ON {table} TO {AppRole}",
            .. t.ExtraPolicies.SelectMany(p => new[]
            {
                $"DROP POLICY IF EXISTS {Q(p.Name)} ON {table}",
                $"CREATE POLICY {Q(p.Name)} ON {table} TO {p.Role} USING ({p.Using})" + (p.Check is null ? "" : $" WITH CHECK ({p.Check})"),
            }),
            .. t.ExtraGrants.SelectMany(g => new[]
            {
                $"GRANT USAGE ON SCHEMA {Q(t.Schema)} TO {g.Role}",
                $"REVOKE ALL ON {table} FROM {g.Role}",
                $"GRANT {g.Privileges} ON {table} TO {g.Role}",
            }),
        ];
    }
}

/// <summary>
/// One-time cluster bootstrap run by a superuser: the migration owner role (<c>keel_owner</c>, owns the tables), the
/// application role (<c>keel_app</c>) and the outbox dispatcher role (<c>keel_dispatcher</c>, granted on <c>keel.outbox</c> only by
/// the migrations): LOGIN, NOSUPERUSER, NOBYPASSRLS, not an owner ⇒ always subject to RLS. Idempotent (re-run it after upgrading).
/// By default PostgreSQL's JIT compiler is switched off for the application and dispatcher roles in this database only
/// (<c>ALTER ROLE … IN DATABASE … SET jit = off</c>): Keel runs many short OLTP queries, and JIT compilation of a query whose plan
/// cost crosses <c>jit_above_cost</c> can take an order of magnitude longer than its execution (per-row business-time periods:
/// 70 ms with JIT vs 8 ms without on 100k rows, bench/RESULTS.md §8). <c>disableJit: false</c> resets the roles to the server default.
/// </summary>
public static class PgBootstrap
{
    public static string Script(string database, string? ownerPassword, string? appPassword, string? dispatcherPassword = null,
        bool disableJit = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(database);
        var o = PostgresDdl.OwnerRole;
        var a = PostgresDdl.AppRole;
        var d = PostgresDdl.DispatcherRole;
        var db = PgSchemaBuilder.Q(database);
        var sb = new StringBuilder();
        sb.Append("DO $keel$\nBEGIN\n");
        sb.Append($"    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '{o}') THEN CREATE ROLE {o}; END IF;\n");
        sb.Append($"    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '{a}') THEN CREATE ROLE {a}; END IF;\n");
        sb.Append($"    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '{d}') THEN CREATE ROLE {d}; END IF;\n");
        sb.Append("END\n$keel$;\n");
        sb.Append($"ALTER ROLE {o} WITH LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS{Password(ownerPassword)};\n");
        sb.Append($"ALTER ROLE {a} WITH LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT{Password(appPassword)};\n");
        sb.Append($"GRANT CONNECT, CREATE, TEMPORARY ON DATABASE {db} TO {o};\n");
        sb.Append($"ALTER ROLE {d} WITH LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS NOINHERIT{Password(dispatcherPassword)};\n");
        sb.Append($"GRANT CONNECT ON DATABASE {db} TO {a};\n");
        sb.Append($"GRANT CONNECT ON DATABASE {db} TO {d};\n");
        sb.Append($"REVOKE CREATE ON SCHEMA public FROM {d};\n");
        sb.Append($"REVOKE CREATE ON SCHEMA public FROM {a};\n");
        foreach (var role in new[] { a, d })
            sb.Append(disableJit ? $"ALTER ROLE {role} IN DATABASE {db} SET jit = off;\n" : $"ALTER ROLE {role} IN DATABASE {db} RESET jit;\n");
        return sb.ToString();
    }

    /// <summary>A SQL string literal (standard_conforming_strings: quotes doubled; NUL rejected).</summary>
    public static string Literal(string value)
    {
        if (value.Contains('\0', StringComparison.Ordinal)) throw new ArgumentException("NUL characters are not allowed.", nameof(value));
        return "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
    }

    private static string Password(string? password) => password is null ? "" : " PASSWORD " + Literal(password);
}
