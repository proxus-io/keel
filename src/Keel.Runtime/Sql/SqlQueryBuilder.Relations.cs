using Keel.Criteria;
using Keel.Metadata;
using Keel.Runtime.Query;
using Keel.Runtime.Security;

namespace Keel.Runtime.Sql;

/// <summary>
/// Relation criteria (<see cref="RelationNode"/>): <c>EXISTS</c> / <c>NOT EXISTS</c> over the related entity, one subquery scope per hop.
/// Every hop carries the tenant predicate (same tenant as the row it starts from), the edge (reference FK either way, or a link table row
/// either way) and the related entity's read predicate of the caller, so an unreadable related object never matches <c>any</c>, is never
/// traversed through (depth 2) and never makes <c>none</c> false: <c>none</c> is exactly <c>NOT any</c> over the readable related
/// objects, the semantics of hidden collection elements (<c>all</c>/<c>count</c> ignore them). Neither answer can reveal a hidden object:
/// <c>none</c> is the complement of <c>any</c>, which sees readable objects only. Never UNKNOWN.
/// </summary>
internal sealed partial class SqlQueryBuilder
{
    /// <summary>The relation node on the row <paramref name="alias"/> of <paramref name="entity"/> (root, collection element or a hop).</summary>
    private string Related(RelationNode node, EntityDescriptor entity, string alias, EntityPermissions? user)
    {
        var subject = RelationCriteria.Resolve(Resolver, entity, node, user);
        var exists = Hop(subject.End, subject.Related, alias, node.Where, node.Depth, user is not null);
        return node.Operator == RelationOperator.Any ? exists : "NOT (" + exists + ")";
    }

    /// <summary>
    /// <c>EXISTS (SELECT 1 FROM related AS cN .. WHERE tenant AND edge(from → cN) AND read(cN) AND (where(cN) [OR next hop from cN]))</c>.
    /// Without <paramref name="where"/> a deeper hop adds nothing (a readable first-hop object already satisfies it).
    /// </summary>
    private string Hop(RelationEnd end, EntityDescriptor related, string from, CriteriaNode? where, int depth, bool userMode)
    {
        var permissions = Permissions.Owner.For(related);
        var read = permissions.ReadPredicate;
        if (read is ConstantNode { Value: false })
        {
            // Nothing readable: validate the nested criteria like SQL would, then fold to the empty answer.
            if (where is not null) CriteriaWalker.Validate(Resolver, related, where, userMode ? permissions : null, Context);
            return Dialect.Literal(false);
        }
        var s = new SqlQueryBuilder(this, related, permissions);
        var conditions = new List<string>
        {
            Column(s.Alias, TenantColumn) + " = " + Column(from, TenantColumn),
            s.Edge(end, from),
        };
        if (read is not ConstantNode) conditions.Add(s.Compile(read, related, s.Alias, null, allowReferences: true));
        if (where is not null)
        {
            var condition = s.Compile(where, related, s.Alias, userMode ? permissions : null, allowReferences: true);
            if (depth > 1) condition = "(" + condition + " OR " + s.Hop(end, related, s.Alias, where, depth - 1, userMode) + ")";
            conditions.Add(condition);
        }
        return "EXISTS (SELECT 1" + s.From() + " WHERE " + string.Join(" AND ", conditions) + ")";
    }

    /// <summary>The edge between the row <paramref name="from"/> (the end's <see cref="RelationEnd.FromEntityId"/>) and this scope's row.</summary>
    private string Edge(RelationEnd end, string from)
    {
        var relation = end.Relation;
        var fromEntity = Resolver.Registry.Get(end.FromEntityId);
        var fromKey = fromEntity.Key ?? throw new KeelQueryException($"'{fromEntity.Caption}' has no key.");
        var key = Root.Key ?? throw new KeelQueryException($"'{Root.Caption}' has no key.");
        if (relation.Storage == RelationStorage.Link)
        {
            var link = relation.Link ?? throw new InvalidOperationException($"Relation '{relation.Id}' has no link table.");
            // Forward: from = owner, this = target. Inverse: from = target, this = owner.
            var (fromColumn, toColumn) = end.IsForward ? (link.OwnerColumn, link.TargetColumn) : (link.TargetColumn, link.OwnerColumn);
            var l = Alias + "l";
            return "EXISTS (SELECT 1 FROM " + LinkTable(link) + " AS " + l + " WHERE " + Column(l, TenantColumn) + " = " + Column(from, TenantColumn)
                + " AND " + Column(l, fromColumn) + " = " + Column(from, fromKey) + " AND " + Column(l, toColumn) + " = " + Column(Alias, key) + ")";
        }
        var member = relation.Member ?? throw new InvalidOperationException($"Relation '{relation.Id}' has no reference member.");
        // Forward: the row holds the FK. Inverse: the related object holds it.
        return end.IsForward ? Column(Alias, key) + " = " + Column(from, member) : Column(Alias, member) + " = " + Column(from, fromKey);
    }
}
