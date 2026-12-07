using System.Text;
using Keel.Metadata;
using Keel.Query;
using Keel.Runtime.Query;
using Keel.Runtime.Security;

namespace Keel.Runtime.Sql;

/// <summary>A compiled export: the row statement (no cursor, <c>LIMIT maxRows + 1</c>), a bounded count probe over the same
/// predicates, and one server-side caption per column (member caption; the reference member's caption for a lookup path).</summary>
public sealed record ExportSpec(SqlCommandSpec Rows, SqlCommandSpec Count, IReadOnlyList<string> Captions, int MaxRows);

public sealed partial class SqlCompiler
{
    /// <summary>
    /// The rows of an export (CSV/XLSX) with the same security as <see cref="BuildRows"/>: tenant, read predicate, client filter,
    /// projection and sort resolved against the caller's readable members (unknown and unreadable fields fail with the same 400).
    /// <c>[Sensitive]</c> members are dropped from a default projection and an explicit select of one fails like an unknown field,
    /// unless <paramref name="includeSensitive"/>. A default projection shows references by their display column only. Grouping, aggregates and cursors are rejected; <c>take</c> is ignored.
    /// </summary>
    public ExportSpec BuildExport(EntityDescriptor entity, QueryRequest request, EntityPermissions permissions, CriteriaContext context,
        int maxRows, bool includeSensitive = false)
    {
        if (entity.Kind != EntityKind.Entity || entity.Key is not { } key)
            throw new KeelQueryException($"'{entity.Caption}' cannot be exported.");
        if (request.GroupBy is not null || request.Aggregates.Count > 0 || request.After is not null)
            throw new KeelQueryException("Export takes filter, sort and select only.");
        ArgumentOutOfRangeException.ThrowIfLessThan(maxRows, 1);
        RequireRead(permissions);
        var b = Begin(entity, permissions, context);
        var where = new List<string> { b.TenantPredicate() };
        List<SqlColumn> columns;
        var captions = new List<string>();
        if (request.Select is null)
        {
            var all = DefaultProjection(b).Where(c => includeSensitive || c.Member is not { Sensitive: true }).ToList();
            // A reference is exported as its display column only (the raw foreign key would repeat the caption with a GUID).
            columns = [.. all.Where(c => c.Kind == SqlColumnKind.Reference || c.Member is not { ReferenceEntityId: not null } m
                || !all.Exists(r => r.Kind == SqlColumnKind.Reference && r.Name.StartsWith(FieldResolver.ReferenceName(m) + ".", StringComparison.Ordinal)))];
            foreach (var c in columns) captions.Add(CaptionOf(entity, c));
        }
        else
        {
            columns = [];
            foreach (var path in request.Select)
            {
                var f = Resolver.Resolve(entity, path, permissions, FieldUsage.Select);
                if (!includeSensitive && (f.Root.Sensitive || f.Leaf.Sensitive)) throw KeelQueryException.Inaccessible(path);
                if (columns.Exists(c => c.Name == f.Path)) continue;
                b.Expression(f);
                columns.Add(ColumnFor(f, isInternal: false));
                captions.Add(f.Root.Caption);
            }
            if (columns.Count == 0) throw new KeelQueryException("Select at least one column to export.");
        }
        if (b.PermissionCriteria(permissions.ReadPredicate) is { } read) where.Add(read);
        if (TreeLevelFilter(entity, request) is { } filter) where.Add(b.UserCriteria(filter));

        var keys = new List<(ResolvedField Field, bool Desc)>();
        foreach (var s in request.Sort)
        {
            var f = Resolver.Resolve(entity, s.Field, permissions, FieldUsage.Sort);
            if (!keys.Exists(k => k.Field.Path == f.Path)) keys.Add((f, s.Descending));
        }
        if (!keys.Exists(k => !k.Field.IsReference && k.Field.Root.IsKey)) keys.Add((new ResolvedField(key.Name, entity, key), false));
        var order = string.Join(", ", keys.Select(k => OrderItem(b.SortExpression(k.Field), k.Desc, k.Field.IsNullable)));

        var whereSql = string.Join(" AND ", where);
        var sql = "SELECT " + SelectList(b, columns, keys) + b.From() + " WHERE " + whereSql + " ORDER BY " + order
            + " LIMIT " + (maxRows + 1) + Dialect.SelectSuffix(b.HasJoins);
        var count = "SELECT count(*)::bigint FROM (SELECT 1" + b.From() + " WHERE " + whereSql + " LIMIT " + (maxRows + 1) + ") AS c";
        var rows = new SqlCommandSpec { Sql = sql, Parameters = b.Parameters, Columns = columns, Limit = maxRows + 1 };
        var probe = new SqlCommandSpec
        {
            Sql = count, Parameters = b.Parameters, Limit = 1,
            Columns = [new SqlColumn("count", DataType.Int64, SqlColumnKind.Count, null)],
        };
        return new ExportSpec(rows, probe, captions, maxRows);
    }

    private string CaptionOf(EntityDescriptor entity, SqlColumn c)
    {
        if (c.Kind != SqlColumnKind.Reference) return c.Member?.Caption ?? c.Name;
        var dot = c.Name.IndexOf('.', StringComparison.Ordinal);
        var reference = dot < 0 ? null : entity.Members.FirstOrDefault(m => m.ReferenceEntityId is not null && FieldResolver.ReferenceName(m) == c.Name[..dot]);
        return reference?.Caption ?? c.Name;
    }

    /// <summary>
    /// <c>SELECT key[, display] FROM entity WHERE tenant AND key IN (..) AND read</c>: the readable objects among <paramref name="ids"/>
    /// and, when the caller can read the display member, their display value (history reference captions). Missing, foreign-tenant and
    /// unreadable ids are absent.
    /// </summary>
    public SqlCommandSpec BuildDisplays(EntityDescriptor entity, IReadOnlyList<Guid> ids, EntityPermissions permissions, CriteriaContext context)
    {
        var key = entity.Key ?? throw new KeelQueryException($"'{entity.Caption}' has no key.");
        var b = Begin(entity, permissions, context);
        var where = new List<string> { b.TenantPredicate() };
        where.Add(ids.Count == 0 || !permissions.CanRead ? Dialect.Literal(false)
            : b.Column(SqlQueryBuilder.RootAlias, key) + " IN (" + string.Join(", ", ids.Select(id => b.Param(TypedValue.Guid(id), key))) + ")");
        if (b.PermissionCriteria(permissions.ReadPredicate) is { } read) where.Add(read);
        var columns = new List<SqlColumn> { new(key.Name, key.DataType, SqlColumnKind.Member, key) };
        var select = new StringBuilder(b.Column(SqlQueryBuilder.RootAlias, key));
        if (!entity.Display.IsKey && permissions.CanRead && permissions.CanReadMember(entity.DisplayIndex))
        {
            columns.Add(new SqlColumn(entity.Display.Name, entity.Display.DataType, SqlColumnKind.Member, entity.Display));
            select.Append(", ").Append(b.Column(SqlQueryBuilder.RootAlias, entity.Display));
        }
        var sql = "SELECT " + select + b.From() + " WHERE " + string.Join(" AND ", where) + Dialect.SelectSuffix(b.HasJoins);
        return new SqlCommandSpec { Sql = sql, Parameters = b.Parameters, Columns = columns, Limit = ids.Count };
    }
}
