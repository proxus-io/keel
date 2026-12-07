using System.Text;
using Keel.Criteria;
using Keel.Metadata;
using Keel.Query;
using Keel.Runtime.Query;
using Keel.Runtime.Security;

namespace Keel.Runtime.Sql;

/// <summary>
/// Tree entities (<see cref="HierarchyAttribute"/>): tree levels of list queries, the breadcrumb (ancestors) of a node and the subtree
/// exclusion of parent pickers. Everything is compiled in user mode: the caller sees the tree formed by the rows it may read. A readable
/// node whose parent is unreadable is a root of that visible tree; child flags count readable children only; ancestors stop at the first
/// unreadable one. No id or caption of an unreadable row is returned.
/// </summary>
public sealed partial class SqlCompiler
{
    /// <summary>Boolean column of tree-level rows: the node has at least one child the caller may read.</summary>
    public const string HasChildrenColumn = "$hasChildren";

    /// <summary>
    /// The client filter of a row query AND, for a tree level (<see cref="QueryRequest.Tree"/>), the level criteria: readable children
    /// of the parent (<c>isChildOf</c>, the parent must be readable), or the visible roots (<c>Parent.Id isNull</c> over the client join:
    /// a null or unreadable parent).
    /// </summary>
    private static CriteriaNode? TreeLevelFilter(EntityDescriptor entity, QueryRequest request)
    {
        if (request.Tree is not { } level) return request.Filter;
        if (entity.Hierarchy is null) throw new KeelQueryException($"'{entity.Caption}' is not a tree entity ([Hierarchy]).");
        CriteriaNode criteria = level.Parent is { } parent
            ? new HierarchyNode(null, HierarchyOperator.ChildOf, Operand.Of(parent))
            : new NullCheckNode(FieldResolver.ReferenceName(entity.HierarchyParent!) + "." + entity.Key!.Name, true);
        return request.Filter is null ? criteria : new GroupNode(GroupOperator.And, [request.Filter, criteria]);
    }

    private static void AppendHasChildren(SqlQueryBuilder b, StringBuilder sql, List<SqlColumn> columns)
    {
        sql.Append(", ").Append(b.HasChildren());
        columns.Add(new SqlColumn(HasChildrenColumn, DataType.Boolean, SqlColumnKind.Capability, null));
    }

    /// <summary>
    /// The readable nodes on the path of node <paramref name="id"/> (itself included): key, display member (key when unreadable) and the
    /// parent member (internal). No row: the node is missing or unreadable (404). The caller walks up from the node while the parent is in
    /// the result: the breadcrumb ends at the first unreadable ancestor.
    /// </summary>
    public SqlCommandSpec BuildPathNodes(EntityDescriptor entity, Guid id, EntityPermissions permissions, CriteriaContext context)
    {
        if (entity.Hierarchy is null || entity.Key is not { } key)
            throw new KeelQueryException($"'{entity.Caption}' is not a tree entity ([Hierarchy]).");
        RequireRead(permissions);
        var parent = entity.HierarchyParent!;
        if (!permissions.CanReadMember(parent.Index)) throw KeelQueryException.Inaccessible(parent.Name);
        var b = Begin(entity, permissions, context);
        var where = new List<string> { b.TenantPredicate() };
        if (b.PermissionCriteria(permissions.ReadPredicate) is { } read) where.Add(read);
        where.Add(b.Column(SqlQueryBuilder.RootAlias, key) + " = ANY ((" + b.NodePathIds(id) + ")::uuid[])");
        var display = permissions.CanReadMember(entity.DisplayIndex) ? entity.Display : key;
        var columns = new List<SqlColumn> { new(key.Name, key.DataType, SqlColumnKind.Member, key) };
        if (!display.IsKey) columns.Add(new(display.Name, display.DataType, SqlColumnKind.Member, display));
        columns.Add(new(parent.Name, parent.DataType, SqlColumnKind.Member, parent, IsInternal: true));
        var sql = new StringBuilder("SELECT ").AppendJoin(", ", columns.Select(c => b.Column(SqlQueryBuilder.RootAlias, c.Member!)))
            .Append(b.From()).Append(" WHERE ").AppendJoin(" AND ", where);
        return new SqlCommandSpec
        {
            Sql = sql.ToString(), Parameters = b.Parameters, Columns = columns, Limit = HierarchyAttribute.MaxAllowedDepth,
        };
    }

    /// <summary>
    /// Parent pickers: <c>NOT isDescendantOf(node, orSelf)</c> as a client criteria, so a node cannot be offered as its own parent or
    /// under its own subtree (the commit rejects cycles regardless). An unreadable node excludes nothing.
    /// </summary>
    public static CriteriaNode ExcludeSubtree(EntityDescriptor entity, Guid node)
    {
        if (entity.Hierarchy is null) throw new KeelQueryException($"'{entity.Caption}' is not a tree entity ([Hierarchy]).");
        return new NotNode(new HierarchyNode(null, HierarchyOperator.DescendantOf, Operand.Of(node), OrSelf: true));
    }

    /// <summary>
    /// <c>SELECT EXISTS (SELECT 1 FROM table AS t WHERE tenant AND key = $id AND predicate)</c> in system mode: a permission predicate
    /// with tree criteria re-checked on a stored row (writes), after the session updated its path.
    /// </summary>
    public SqlCommandSpec BuildSatisfies(EntityDescriptor entity, Guid id, CriteriaNode predicate, CriteriaContext context)
    {
        var key = entity.Key ?? throw new KeelQueryException($"'{entity.Caption}' has no key.");
        var b = Begin(entity, SystemPermissions.For(Registry).For(entity), context);
        var where = new List<string> { b.TenantPredicate(), b.Column(SqlQueryBuilder.RootAlias, key) + " = " + b.Param(TypedValue.Guid(id), key) };
        if (b.PermissionCriteria(predicate) is { } guard) where.Add(guard);
        var sql = "SELECT EXISTS (SELECT 1" + b.From() + " WHERE " + string.Join(" AND ", where) + ")";
        return new SqlCommandSpec
        {
            Sql = sql, Parameters = b.Parameters, Columns = [new SqlColumn("ok", DataType.Boolean, SqlColumnKind.Capability, null)], Limit = 1,
        };
    }

    /// <summary>
    /// Walks the breadcrumb of <paramref name="id"/> over the rows of <see cref="BuildPathNodes"/> (key, [display], parent): the readable
    /// ancestors from the root side down to the parent, stopping at the first unreadable one. Null: the node itself is not in the rows.
    /// </summary>
    public static List<TypedValue[]>? Breadcrumb(Guid id, IReadOnlyList<TypedValue[]> rows)
    {
        var byId = new Dictionary<Guid, TypedValue[]>(rows.Count);
        foreach (var r in rows) byId[r[0].AsGuid] = r;
        if (!byId.TryGetValue(id, out var current)) return null;
        var chain = new List<TypedValue[]>();
        var seen = new HashSet<Guid> { id };
        while (current[^1] is { IsNull: false } p && seen.Add(p.AsGuid) && byId.TryGetValue(p.AsGuid, out var parent))
        {
            chain.Add(parent);
            current = parent;
        }
        chain.Reverse();
        return chain;
    }
}
