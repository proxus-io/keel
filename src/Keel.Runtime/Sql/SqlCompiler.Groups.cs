using System.Text;
using Keel.Metadata;
using Keel.Query;
using Keel.Runtime.Query;
using Keel.Runtime.Security;

namespace Keel.Runtime.Sql;

public sealed partial class SqlCompiler
{
    /// <summary>
    /// Single-level grouping (or totals when <see cref="QueryRequest.GroupBy"/> is null):
    /// <c>SELECT key, count(*), agg(..) ... WHERE tenant AND read AND filter GROUP BY key ORDER BY key LIMIT 1001</c>.
    /// The permission predicate is applied BEFORE grouping, so counts and aggregates never include unreadable rows,
    /// and only readable members can be grouped or aggregated. Telemetry rollups use the larger group time window.
    /// Columns: [group key], "count", then one column per aggregate named like <c>Sum(Price)</c>.
    /// </summary>
    public SqlCommandSpec BuildGroups(EntityDescriptor entity, QueryRequest request, EntityPermissions permissions, CriteriaContext context,
        CollectionScope? scope = null)
    {
        RequireRead(permissions);
        if (request.After is not null)
            throw new KeelQueryException("Cursor paging is not supported for grouped queries.");
        var b = Begin(entity, permissions, context);
        var where = new List<string> { b.TenantPredicate() };
        if (scope is not null) where.Add(ScopePredicate(b, entity, scope));
        if (b.PermissionCriteria(permissions.ReadPredicate) is { } read) where.Add(read);
        if (entity.Kind == EntityKind.Telemetry) where.Add(TimeRange(b, request, Options.MaxTelemetryGroupRange));
        if (TreeLevelFilter(entity, request) is { } filter) where.Add(b.UserCriteria(filter));

        var columns = new List<SqlColumn>();
        var select = new List<string>();
        string? groupExpr = null;
        var groupNullable = false;
        var groupType = DataType.Int32;
        if (request.GroupBy is { } groupBy)
        {
            var g = Resolver.Resolve(entity, groupBy, permissions, FieldUsage.Group);
            groupExpr = b.Expression(g);
            groupNullable = g.IsNullable;
            groupType = g.DataType;
            columns.Add(new SqlColumn(g.Path, g.DataType, SqlColumnKind.GroupKey, g.Leaf));
            select.Add(groupExpr);
        }
        columns.Add(new SqlColumn("count", DataType.Int64, SqlColumnKind.Count, null));
        select.Add("count(*)");

        foreach (var a in request.Aggregates)
        {
            var f = Resolver.Resolve(entity, a.Field, permissions, FieldUsage.Aggregate);
            FieldResolver.CheckAggregate(f, a.Function);
            var name = AggregateLabel(a.Function) + "(" + f.Path + ")";
            if (columns.Exists(c => c.Name == name)) continue;
            columns.Add(new SqlColumn(name, Dialect.AggregateType(a.Function, f.DataType), SqlColumnKind.Aggregate, f.Leaf));
            select.Add(FieldResolver.AggregateName(a.Function) + "(" + b.Expression(f) + ")");
        }

        var desc = false;
        foreach (var s in request.Sort)
        {
            if (request.GroupBy is null || s.Field != request.GroupBy)
                throw new KeelQueryException("Grouped queries can only be sorted by the group field.");
            desc = s.Descending;
        }

        var sql = new StringBuilder("SELECT ").AppendJoin(", ", select).Append(b.From())
            .Append(" WHERE ").AppendJoin(" AND ", where);
        int? limit = null;
        if (groupExpr is not null)
        {
            limit = SqlCompilerOptions.MaxGroups + 1;
            sql.Append(" GROUP BY ").Append(groupExpr)
                .Append(" ORDER BY ").Append(OrderItem(b.SortExpression(groupExpr, groupType), desc, groupNullable))
                .Append(" LIMIT ").Append(limit.Value);
        }
        sql.Append(Dialect.SelectSuffix(b.HasJoins));
        return new SqlCommandSpec { Sql = sql.ToString(), Parameters = b.Parameters, Columns = columns, Limit = limit };
    }

    public static string AggregateLabel(AggregateFunction fn) => fn switch
    {
        AggregateFunction.Count => "Count",
        AggregateFunction.Sum => "Sum",
        AggregateFunction.Min => "Min",
        AggregateFunction.Max => "Max",
        AggregateFunction.Avg => "Avg",
        _ => throw new ArgumentOutOfRangeException(nameof(fn)),
    };
}
