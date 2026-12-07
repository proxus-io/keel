using Keel.Criteria;
using Keel.Metadata;
using Keel.Runtime.Query;
using Keel.Runtime.Security;

namespace Keel.Runtime.Sql;

public sealed partial class SqlCompiler
{
    /// <summary>
    /// <c>SELECT EXISTS (SELECT 1 FROM target WHERE tenant AND key = $k AND targetRead AND criteria)</c>: whether the caller may reference
    /// the target object <paramref name="key"/> under a bound data source criteria (<see cref="DataSourceCriteria"/>). The criteria is
    /// compiled in user mode with the caller's permissions of the target (an unreadable field fails like in a query: callers treat the
    /// exception as "not allowed"). Returns null when the caller cannot read the target at all (nothing can be referenced).
    /// </summary>
    public SqlCommandSpec? BuildDataSourceProbe(EntityDescriptor target, Guid key, CriteriaNode criteria, EntityPermissions permissions,
        CriteriaContext context)
    {
        var keyMember = target.Key ?? throw new NotSupportedException($"'{target.Id}' has no key.");
        if (!permissions.CanRead) return null;
        var b = Begin(target, permissions, context);
        var where = new List<string>
        {
            b.TenantPredicate(),
            b.Column(SqlQueryBuilder.RootAlias, keyMember) + " = " + b.Param(TypedValue.Guid(key), keyMember),
        };
        if (b.PermissionCriteria(permissions.ReadPredicate) is { } read) where.Add(read);
        where.Add(b.UserCriteria(criteria));
        var sql = "SELECT EXISTS (SELECT 1" + b.From() + " WHERE " + string.Join(" AND ", where) + ")";
        return new SqlCommandSpec
        {
            Sql = sql, Parameters = b.Parameters, Limit = 1,
            Columns = [new SqlColumn("exists", DataType.Boolean, SqlColumnKind.Member, null)],
        };
    }
}
