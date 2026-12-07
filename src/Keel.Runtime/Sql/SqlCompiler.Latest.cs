using System.Text;
using Keel.Criteria;
using Keel.Metadata;
using Keel.Runtime.Query;
using Keel.Runtime.Security;

namespace Keel.Runtime.Sql;

public sealed partial class SqlCompiler
{
    /// <summary>Column names of the latest-value statement (key, time of the newest reading, then one value per member).</summary>
    public const string LatestKeyColumn = "$key", LatestTimeColumn = "$time";

    /// <summary>
    /// The newest reading per object of a telemetry source: <c>SELECT key, max(time), argMax(value, time).. WHERE tenant AND read AND
    /// time &gt;= from AND time &lt; to AND key IN (ids) [AND tag] GROUP BY key LIMIT ids</c>. Fields are resolved with the caller's
    /// permissions (unreadable members are 400s, like every telemetry query); the read predicate filters rows before aggregating, so a
    /// hidden reading is never the "latest". ClickHouse only.
    /// </summary>
    public SqlCommandSpec BuildLatest(EntityDescriptor source, EntityPermissions permissions, CriteriaContext context, string keyMember,
        IReadOnlyList<Guid> ids, IReadOnlyList<string> values, CriteriaNode? filter, DateTimeOffset from, DateTimeOffset to)
    {
        if (Dialect is not ClickHouseDialect) throw new NotSupportedException("Latest values are compiled for ClickHouse only.");
        if (source.Kind != EntityKind.Telemetry) throw new KeelQueryException($"'{source.Caption}' is not a telemetry entity.");
        RequireRead(permissions);
        if (ids.Count == 0 || values.Count == 0) throw new ArgumentException("Latest values need ids and members.");
        var b = Begin(source, permissions, context);
        var key = Resolver.Resolve(source, keyMember, permissions, FieldUsage.Group);
        var time = Resolver.Resolve(source, source.Members[source.TimeIndex].Name, permissions, FieldUsage.Aggregate);
        var keyExpr = b.Expression(key);
        var timeExpr = b.Expression(time);
        var where = new List<string> { b.TenantPredicate() };
        if (b.PermissionCriteria(permissions.ReadPredicate) is { } read) where.Add(read);
        where.Add(timeExpr + " >= " + b.Param(TypedValue.DateTime(from), time.Leaf) + " AND " + timeExpr + " < " + b.Param(TypedValue.DateTime(to), time.Leaf));
        where.Add(keyExpr + " IN (" + string.Join(", ", ids.Select(id => b.Param(TypedValue.Guid(id), key.Leaf))) + ")");
        if (filter is not null) where.Add(b.UserCriteria(filter));

        var select = new List<string> { keyExpr, "max(" + timeExpr + ")" };
        var columns = new List<SqlColumn>
        {
            new(LatestKeyColumn, DataType.Guid, SqlColumnKind.GroupKey, key.Leaf),
            new(LatestTimeColumn, time.Leaf.DataType, SqlColumnKind.Aggregate, time.Leaf),
        };
        foreach (var name in values)
        {
            var f = Resolver.Resolve(source, name, permissions, FieldUsage.Aggregate);
            select.Add("argMax(" + b.Expression(f) + ", " + timeExpr + ")");
            columns.Add(new SqlColumn(f.Path, f.DataType, SqlColumnKind.Aggregate, f.Leaf));
        }
        var sql = new StringBuilder("SELECT ").AppendJoin(", ", select).Append(b.From())
            .Append(" WHERE ").AppendJoin(" AND ", where)
            .Append(" GROUP BY ").Append(keyExpr)
            .Append(" LIMIT ").Append(ids.Count)
            .Append(Dialect.SelectSuffix(b.HasJoins));
        return new SqlCommandSpec { Sql = sql.ToString(), Parameters = b.Parameters, Columns = columns, Limit = ids.Count };
    }
}
