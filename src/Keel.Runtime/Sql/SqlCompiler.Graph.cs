using System.Globalization;
using System.Text;
using Keel.Metadata;
using Keel.Runtime.Graph;
using Keel.Runtime.Query;
using Keel.Runtime.Security;

namespace Keel.Runtime.Sql;

public sealed partial class SqlCompiler
{
    /// <summary>Columns of <see cref="BuildNeighbors"/>: frontier node, neighbor key, neighbor label (null when unreadable), readable neighbors of the frontier node.</summary>
    public const int NeighborSource = 0, NeighborId = 1, NeighborLabel = 2, NeighborTotal = 3;

    /// <summary>
    /// One hop of the graph engine, batched for a whole frontier: the neighbors of every <paramref name="frontier"/> object (all of
    /// <see cref="RelationEnd.FromEntityId"/>, already known readable by the caller) along <paramref name="end"/>, at most
    /// <paramref name="perSourceCap"/> per frontier object (ordered by label, then key) with the number of readable neighbors per frontier
    /// object. The neighbor entity is the statement root: tenant predicate first, then the edge condition, then the neighbor's read predicate
    /// (an unreadable neighbor is absent and never counted). The edge itself is never read in system mode beyond the FK / link row joined
    /// to the readable frontier, and only for ends the caller may traverse (<see cref="GraphRules.CanTraverse"/>; otherwise nothing matches).
    /// </summary>
    public SqlCommandSpec BuildNeighbors(RelationEnd end, IReadOnlyList<Guid> frontier, EffectivePermissions permissions, CriteriaContext context,
        int perSourceCap)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(perSourceCap, 1);
        var relation = end.Relation;
        var neighbor = Registry.Get(end.ToEntityId);
        var from = Registry.Get(end.FromEntityId);
        var key = neighbor.Key ?? throw new KeelQueryException($"'{neighbor.Caption}' has no key.");
        var fromKey = from.Key ?? throw new KeelQueryException($"'{from.Caption}' has no key.");
        var p = permissions.For(neighbor);
        var b = Begin(neighbor, p, context);
        const string t = SqlQueryBuilder.RootAlias;
        var where = new List<string> { b.TenantPredicate() };
        var allowed = frontier.Count > 0 && GraphRules.CanTraverse(permissions, end);
        string ids() => string.Join(", ", frontier.Select(id => b.Param(TypedValue.Guid(id), null)));
        string source;
        var join = "";
        if (!allowed)
        {
            source = b.Column(t, key);
            where.Add(Dialect.Literal(false));
        }
        else if (relation.Storage == RelationStorage.Link)
        {
            var link = relation.Link ?? throw new InvalidOperationException($"Relation '{relation.Id}' has no link table.");
            // Forward: frontier = owners, neighbors = targets. Inverse: frontier = targets, neighbors = owners.
            var (fromColumn, toColumn) = end.IsForward ? (link.OwnerColumn, link.TargetColumn) : (link.TargetColumn, link.OwnerColumn);
            source = b.Column("gl", fromColumn);
            join = " JOIN " + b.LinkTable(link) + " AS gl ON " + b.Column("gl", SqlQueryBuilder.TenantColumn) + " = " + b.Column(t, SqlQueryBuilder.TenantColumn)
                + " AND " + b.Column("gl", toColumn) + " = " + b.Column(t, key);
            where.Add(source + " IN (" + ids() + ")");
        }
        else
        {
            var member = relation.Member ?? throw new InvalidOperationException($"Relation '{relation.Id}' has no reference member.");
            if (end.IsForward)
            {
                // Frontier = sources holding the FK, neighbors = the referenced targets.
                source = b.Column("gs", fromKey);
                join = " JOIN " + Dialect.Table(from) + " AS gs ON " + b.Column("gs", SqlQueryBuilder.TenantColumn) + " = " + b.Column(t, SqlQueryBuilder.TenantColumn)
                    + " AND " + b.Column("gs", member) + " = " + b.Column(t, key);
                where.Add(source + " IN (" + ids() + ")");
            }
            else
            {
                // Frontier = targets, neighbors = the sources referencing them.
                source = b.Column(t, member);
                where.Add(source + " IN (" + ids() + ")");
            }
        }
        if (b.PermissionCriteria(p.ReadPredicate) is { } read) where.Add(read);

        var display = neighbor.Display;
        var labelReadable = !display.IsKey && display.ReferenceEntityId is null && p.CanReadMember(display.Index);
        var label = labelReadable ? b.Column(t, display) : "NULL::text";
        var order = labelReadable ? label + " NULLS LAST, " + b.Column(t, key) : b.Column(t, key);
        var sql = new StringBuilder("SELECT g.src, g.id, g.label, g.total FROM (SELECT ")
            .Append(source).Append(" AS src, ").Append(b.Column(t, key)).Append(" AS id, ").Append(label).Append(" AS label, ")
            .Append("count(*) OVER (PARTITION BY ").Append(source).Append(") AS total, ")
            .Append("row_number() OVER (PARTITION BY ").Append(source).Append(" ORDER BY ").Append(order).Append(") AS rn")
            .Append(b.From()).Append(join).Append(" WHERE ").AppendJoin(" AND ", where)
            .Append(") AS g WHERE g.rn <= ").Append(perSourceCap.ToString(CultureInfo.InvariantCulture)).Append(" ORDER BY g.src, g.rn");
        return new SqlCommandSpec
        {
            Sql = sql.ToString(),
            Parameters = b.Parameters,
            Limit = Math.Max(1, frontier.Count) * perSourceCap,
            Columns =
            [
                new SqlColumn("src", DataType.Guid, SqlColumnKind.Member, null),
                new SqlColumn("id", DataType.Guid, SqlColumnKind.Member, null),
                new SqlColumn("label", labelReadable ? display.DataType : DataType.String, SqlColumnKind.Member, labelReadable ? display : null),
                new SqlColumn("total", DataType.Int64, SqlColumnKind.Count, null),
            ],
        };
    }
}
