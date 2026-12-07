using System.Text;
using System.Text.RegularExpressions;
using Keel.Data.Postgres.Ddl;

namespace Keel.Data.Postgres.Migrations;

/// <summary>A schema change script: additive <see cref="Statements"/> and refused-by-default <see cref="Destructive"/> ones.</summary>
public sealed class MigrationPlan(IReadOnlyList<string> statements, IReadOnlyList<string> destructive)
{
    public IReadOnlyList<string> Statements { get; } = statements;
    /// <summary>Statements that can lose data (DROP TABLE/COLUMN, narrowing type changes, SET NOT NULL).</summary>
    public IReadOnlyList<string> Destructive { get; } = destructive;
    public bool IsEmpty => Statements.Count == 0 && Destructive.Count == 0;

    /// <summary>SQL text; destructive statements are appended commented out for manual review.</summary>
    public string ToSql()
    {
        var sb = new StringBuilder();
        foreach (var s in Statements) sb.Append(s).Append(";\n\n");
        if (Destructive.Count > 0)
        {
            sb.Append("-- DESTRUCTIVE CHANGES (emitted commented out; review, back up, then apply deliberately):\n");
            foreach (var s in Destructive)
                foreach (var line in (s + ";").Split('\n')) sb.Append("-- ").Append(line).Append('\n');
        }
        return sb.ToString();
    }
}

/// <summary>
/// Diffs two <see cref="PgSnapshot"/>s into ordered DDL: new schemas, table moves/renames (by stable entity id or
/// <c>[RenamedFrom]</c>), new tables (with RLS and grants), column add/rename/widen/relax, constraint and index changes.
/// Anything that can lose data is reported in <see cref="MigrationPlan.Destructive"/> instead of being emitted.
/// </summary>
public static partial class MigrationDiffer
{
    public static MigrationPlan Diff(PgSnapshot previous, PgSnapshot current)
    {
        var schemas = new List<string>();
        var renames = new List<string>();
        var creates = new List<string>();
        var dropConstraints = new List<string>();
        var columns = new List<string>();
        var checks = new List<string>();
        var foreignKeys = new List<string>();
        var indexes = new List<string>();
        var security = new List<string>();
        var destructive = new List<string>();

        foreach (var s in current.Schemas.Where(s => !previous.Schemas.Contains(s)))
            schemas.AddRange(PostgresDdl.CreateSchema(s));

        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var cur in current.Tables)
        {
            var prev = Match(previous, cur, used);
            if (prev is null)
            {
                creates.Add(PostgresDdl.CreateTable(cur));
                if (cur.PartitionBy is not null) creates.Add(PostgresDdl.CreateDefaultPartition(cur));
                foreignKeys.AddRange(cur.ForeignKeys.Select(fk => PostgresDdl.AddForeignKey(cur, fk)));
                indexes.AddRange(cur.Indexes.Select(i => PostgresDdl.CreateIndex(cur, i)));
                security.AddRange(PostgresDdl.Security(cur));
                continue;
            }
            used.Add(prev.Entity);
            if (prev.Schema != cur.Schema)
                renames.Add($"ALTER TABLE {PostgresDdl.TableName(prev)} SET SCHEMA {Q(cur.Schema)}");
            if (prev.Name != cur.Name)
                renames.Add($"ALTER TABLE {PostgresDdl.TableName(cur.Schema, prev.Name)} RENAME TO {Q(cur.Name)}");
            if (prev.PartitionBy != cur.PartitionBy)
                throw new MigrationException($"Changing the partitioning of {PostgresDdl.TableName(cur)} requires a manual migration.");
            DiffColumns(prev, cur, columns, destructive);
            if (cur.TreeParent is { } parent && prev.FindColumn(Metadata.HierarchyDescriptor.PathColumn) is null)
                indexes.AddRange(TreeBackfill(cur, parent));
            if (!prev.SameSecurity(cur))
            {
                foreach (var p in prev.ExtraPolicies.Where(p => !cur.ExtraPolicies.Any(c => c.Name == p.Name)))
                    security.Add($"DROP POLICY IF EXISTS {Q(p.Name)} ON {PostgresDdl.TableName(cur)}");
                foreach (var g in prev.ExtraGrants.Where(g => !cur.ExtraGrants.Any(c => c.Role == g.Role)))
                    security.Add($"REVOKE ALL ON {PostgresDdl.TableName(cur)} FROM {g.Role}");
                if (prev.AppPrivileges != cur.AppPrivileges) security.Add($"REVOKE ALL ON {PostgresDdl.TableName(cur)} FROM {PostgresDdl.AppRole}");
                security.AddRange(PostgresDdl.Security(cur));
            }
            else if (prev.OwnerColumn != cur.OwnerColumn || prev.OwnerBypass != cur.OwnerBypass)
                security.AddRange(cur.OwnerColumn is null
                    ? [$"DROP POLICY IF EXISTS {PostgresDdl.OwnerPolicyName} ON {PostgresDdl.TableName(cur)}"]
                    : PostgresDdl.Security(cur));

            foreach (var c in prev.Checks)
                if (!cur.Checks.Any(x => x.Name == c.Name && x.Expression == c.Expression))
                    dropConstraints.Add(PostgresDdl.DropConstraint(cur, c.Name));
            foreach (var c in cur.Checks)
                if (!prev.Checks.Any(x => x.Name == c.Name && x.Expression == c.Expression))
                    checks.Add(PostgresDdl.AddCheck(cur, c));

            foreach (var fk in prev.ForeignKeys)
                if (!cur.ForeignKeys.Any(x => SameForeignKey(x, fk)))
                    dropConstraints.Add(PostgresDdl.DropConstraint(cur, fk.Name));
            foreach (var fk in cur.ForeignKeys)
                if (!prev.ForeignKeys.Any(x => SameForeignKey(x, fk)))
                    foreignKeys.Add(PostgresDdl.AddForeignKey(cur, fk));

            foreach (var i in prev.Indexes)
                if (!cur.Indexes.Any(x => x.SameAs(i)))
                    dropConstraints.Add(PostgresDdl.DropIndex(cur.Schema, i.Name));
            foreach (var i in cur.Indexes)
                if (!prev.Indexes.Any(x => x.SameAs(i)))
                    indexes.Add(PostgresDdl.CreateIndex(cur, i));
        }

        foreach (var prev in previous.Tables.Where(t => !used.Contains(t.Entity)))
            destructive.Add($"DROP TABLE {PostgresDdl.TableName(prev)}");
        foreach (var s in previous.Schemas.Where(s => !current.Schemas.Contains(s)))
            destructive.Add($"DROP SCHEMA {Q(s)} RESTRICT");

        List<string> all = [.. schemas, .. renames, .. dropConstraints, .. creates, .. columns, .. checks, .. foreignKeys, .. indexes, .. security];
        return new MigrationPlan(all, destructive);
    }

    /// <summary>
    /// Back-fills <c>tree_path</c> of the existing rows of a table that just became a tree: a recursive walk from the roots (rows in a
    /// parent cycle keep ''). The tables FORCE row-level security, which binds the owner too, so the migration lifts FORCE for the
    /// statement (in the migration transaction) and restores it.
    /// </summary>
    private static IEnumerable<string> TreeBackfill(PgTable t, string parent)
    {
        var table = PostgresDdl.TableName(t);
        var key = Q(t.PrimaryKey[^1]);
        var p = Q(parent);
        var tenant = Q(PgSchemaBuilder.TenantColumn);
        var path = Q(Metadata.HierarchyDescriptor.PathColumn);
        yield return $"ALTER TABLE {table} NO FORCE ROW LEVEL SECURITY";
        yield return $"WITH RECURSIVE tree ({tenant}, {key}, {path}) AS (" +
                     $"SELECT {tenant}, {key}, '/' || replace({key}::text, '-', '') || '/' FROM {table} WHERE {p} IS NULL " +
                     $"UNION ALL SELECT c.{tenant}, c.{key}, tree.{path} || replace(c.{key}::text, '-', '') || '/' FROM {table} AS c " +
                     $"JOIN tree ON c.{tenant} = tree.{tenant} AND c.{p} = tree.{key}) " +
                     $"UPDATE {table} AS t SET {path} = tree.{path} FROM tree WHERE t.{tenant} = tree.{tenant} AND t.{key} = tree.{key}";
        yield return $"ALTER TABLE {table} FORCE ROW LEVEL SECURITY";
    }

    private static PgTable? Match(PgSnapshot previous, PgTable cur, HashSet<string> used)
    {
        if (previous.FindTable(cur.Entity) is { } same && !used.Contains(same.Entity)) return same;
        var module = cur.Entity[..Math.Max(0, cur.Entity.IndexOf('.', StringComparison.Ordinal))];
        foreach (var old in cur.RenamedFrom)
        {
            var id = old.Contains('.', StringComparison.Ordinal) ? old : module + "." + old;
            if (previous.FindTable(id) is { } renamed && !used.Contains(renamed.Entity)) return renamed;
        }
        return null;
    }

    private static void DiffColumns(PgTable prev, PgTable cur, List<string> output, List<string> destructive)
    {
        var table = PostgresDdl.TableName(cur);
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var c in cur.Columns)
        {
            var p = prev.Columns.FirstOrDefault(x => x.Name == c.Name && !used.Contains(x.Name))
                ?? (c.Member is null ? null : prev.Columns.FirstOrDefault(x => x.Member == c.Member && !used.Contains(x.Name)))
                ?? (c.RenamedFrom ?? []).Select(old => prev.Columns.FirstOrDefault(x => x.Member == old && !used.Contains(x.Name)))
                    .FirstOrDefault(x => x is not null);
            if (p is null)
            {
                AddColumn(table, c, output);
                continue;
            }
            used.Add(p.Name);
            if (p.Name != c.Name) output.Add($"ALTER TABLE {table} RENAME COLUMN {Q(p.Name)} TO {Q(c.Name)}");
            var column = Q(c.Name);
            if (p.Type != c.Type || p.Collation != c.Collation)
            {
                var type = c.Type + (c.Collation is null ? "" : " COLLATE " + Q(c.Collation));
                if (p.Collation == c.Collation && IsWidening(p.Type, c.Type))
                    output.Add($"ALTER TABLE {table} ALTER COLUMN {column} TYPE {type}");
                else
                    destructive.Add($"ALTER TABLE {table} ALTER COLUMN {column} TYPE {type} USING {column}::{c.Type}");
            }
            if (p.Nullable && !c.Nullable) destructive.Add($"ALTER TABLE {table} ALTER COLUMN {column} SET NOT NULL");
            if (!p.Nullable && c.Nullable) output.Add($"ALTER TABLE {table} ALTER COLUMN {column} DROP NOT NULL");
            if (p.Default != c.Default)
                output.Add(c.Default is null
                    ? $"ALTER TABLE {table} ALTER COLUMN {column} DROP DEFAULT"
                    : $"ALTER TABLE {table} ALTER COLUMN {column} SET DEFAULT {c.Default}");
        }
        foreach (var p in prev.Columns.Where(x => !used.Contains(x.Name)))
            destructive.Add($"ALTER TABLE {table} DROP COLUMN {Q(p.Name)}");
    }

    /// <summary>
    /// ADD COLUMN. A NOT NULL column without a model default is back-filled with the type's zero value (then the default
    /// is dropped again, so the database matches the snapshot); types without a zero value fail on non-empty tables.
    /// </summary>
    private static void AddColumn(string table, PgColumn c, List<string> output)
    {
        if (c.Nullable || c.Default is not null || ZeroValue(c.Type) is not { } zero)
        {
            output.Add($"ALTER TABLE {table} ADD COLUMN {PostgresDdl.ColumnDefinition(c)}");
            return;
        }
        output.Add($"ALTER TABLE {table} ADD COLUMN {PostgresDdl.ColumnDefinition(c with { Default = zero })}");
        output.Add($"ALTER TABLE {table} ALTER COLUMN {Q(c.Name)} DROP DEFAULT");
    }

    private static string? ZeroValue(string type) => type switch
    {
        "integer" or "bigint" or "double precision" => "0",
        "boolean" => "false",
        "text" => "''",
        _ when type.StartsWith("numeric", StringComparison.Ordinal) => "0",
        _ when type.StartsWith("varchar", StringComparison.Ordinal) => "''",
        _ => null,
    };

    /// <summary>Type changes that never lose data: varchar(n)→varchar(m≥n)/text, integer→bigint, numeric(p,s)→numeric(p'≥p, s'≥s with p'-s'≥p-s).</summary>
    public static bool IsWidening(string from, string to)
    {
        if (from == to) return true;
        if (Varchar().Match(from) is { Success: true } vf)
        {
            if (to == "text") return true;
            return Varchar().Match(to) is { Success: true } vt && Int(vt, 1) >= Int(vf, 1);
        }
        if (from == "integer" && to == "bigint") return true;
        if (Numeric().Match(from) is { Success: true } nf && Numeric().Match(to) is { Success: true } nt)
        {
            int p1 = Int(nf, 1), s1 = Int(nf, 2), p2 = Int(nt, 1), s2 = Int(nt, 2);
            return s2 >= s1 && p2 - s2 >= p1 - s1;
        }
        return false;
    }

    private static int Int(Match m, int group) => int.Parse(m.Groups[group].Value, System.Globalization.CultureInfo.InvariantCulture);

    private static bool SameForeignKey(PgForeignKey a, PgForeignKey b) =>
        a.Name == b.Name && a.RefSchema == b.RefSchema && a.RefTable == b.RefTable
        && a.Columns.SequenceEqual(b.Columns) && a.RefColumns.SequenceEqual(b.RefColumns) && a.OnDelete == b.OnDelete;

    private static string Q(string identifier) => PgSchemaBuilder.Q(identifier);

    [GeneratedRegex(@"^varchar\((\d+)\)$")]
    private static partial Regex Varchar();

    [GeneratedRegex(@"^numeric\((\d+),(\d+)\)$")]
    private static partial Regex Numeric();
}
