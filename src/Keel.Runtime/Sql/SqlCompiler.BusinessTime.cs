using System.Text;
using Keel.Metadata;
using Keel.Runtime.BusinessTime;
using Keel.Runtime.Query;
using Keel.Runtime.Security;

namespace Keel.Runtime.Sql;

/// <summary>Business zone and work calendar of objects (the per-row expressions of <see cref="SqlQueryBuilder"/>, projected).</summary>
public sealed partial class SqlCompiler
{
    /// <summary>Most ids of one <see cref="BuildBusinessKeys"/> statement.</summary>
    public const int MaxBusinessKeyIds = 500;

    /// <summary>
    /// <c>SELECT t.id, zone, calendar FROM entity AS t WHERE tenant AND t.id IN (..) [AND read(t)]</c>: the stored business zone and work
    /// calendar name of each object through its business-zone path (NULL where the path has none). With <paramref name="permissions"/>
    /// (user mode) only readable objects are returned and every hop is read like a per-row criteria (an unreadable site yields NULL); with
    /// null (system mode: ingest, alarms) the true values.
    /// </summary>
    public SqlCommandSpec BuildBusinessKeys(EntityDescriptor entity, IReadOnlyList<Guid> ids, EntityPermissions? permissions, CriteriaContext context)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var key = entity.Key ?? throw new KeelQueryException($"'{entity.Caption}' has no key.");
        var path = BusinessZonePath.Of(Registry, entity) ?? throw new KeelQueryException($"'{entity.Caption}' has no business zone.");
        if (ids.Count is 0 or > MaxBusinessKeyIds) throw new KeelQueryException($"Between 1 and {MaxBusinessKeyIds} ids.");
        var effective = permissions ?? SystemPermissions.For(Registry).For(entity);
        if (permissions is not null) RequireRead(permissions);
        var b = Begin(entity, effective, context);
        var userMode = permissions is not null;
        // The tenant parameter must be p1 (PostgresExecutor.CheckTenant): bind it before the zone lookups add their own parameters.
        var where = new List<string> { b.TenantPredicate() };
        var zone = b.ValueOf(path, 0, SqlQueryBuilder.RootAlias, userMode, calendar: false) ?? "NULL";
        var calendar = b.ValueOf(path, 0, SqlQueryBuilder.RootAlias, userMode, calendar: true) ?? "NULL";
        var list = new StringBuilder();
        foreach (var id in ids.Distinct())
        {
            if (list.Length > 0) list.Append(", ");
            list.Append(b.Param(TypedValue.Guid(id), key));
        }
        where.Add(b.Column(SqlQueryBuilder.RootAlias, key) + " IN (" + list + ")");
        if (userMode && b.PermissionCriteria(effective.ReadPredicate) is { } read) where.Add(read);
        var sql = "SELECT " + b.Column(SqlQueryBuilder.RootAlias, key) + ", CAST(" + zone + " AS text), CAST(" + calendar + " AS text)"
            + b.From() + " WHERE " + string.Join(" AND ", where);
        return new SqlCommandSpec
        {
            Sql = sql,
            Parameters = b.Parameters,
            Columns =
            [
                new(key.Name, DataType.Guid, SqlColumnKind.Member, key),
                new("zone", DataType.String, SqlColumnKind.GroupKey, null),
                new("calendar", DataType.String, SqlColumnKind.GroupKey, null),
            ],
            Limit = MaxBusinessKeyIds,
        };
    }
}
