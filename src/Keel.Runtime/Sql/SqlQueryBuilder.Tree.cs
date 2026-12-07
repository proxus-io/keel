using Keel.Criteria;
using Keel.Metadata;
using Keel.Runtime.Query;
using Keel.Runtime.Security;

namespace Keel.Runtime.Sql;

/// <summary>
/// Tree criteria (<see cref="HierarchyNode"/>) over the materialized path column <see cref="HierarchyDescriptor.PathColumn"/>
/// (<c>/{root}/../{self}/</c>, 32 lowercase hex digits per id, <c>COLLATE "C"</c>). Because the path alphabet is <c>0-9a-f/</c> and
/// <c>'/'</c> + 1 = <c>'0'</c>, the strict descendants of a node with path <c>p</c> are exactly the paths in the open range
/// (<c>p</c>, <c>left(p, -1) || '0'</c>): an index range scan on <c>(tenant_id, tree_path)</c>. Ancestors are the ids listed in a path
/// (primary-key lookups). Every node is never UNKNOWN (EXISTS), so NOT behaves two-valued.
/// <para>User mode (client criteria): the anchor rows carry the tree entity's read predicate (an unreadable anchor matches nothing) and
/// a reference subject's target row too; the nested <c>where</c> is a client criteria of the tree entity. System mode (permission
/// predicates): no read predicates, the true tree.</para>
/// </summary>
internal sealed partial class SqlQueryBuilder
{
    /// <summary>
    /// The parent member of a tree entity whose rows are not all readable: user queries (select, filter, sort, group) see it through the
    /// parent's client join, so it is NULL where the parent is unreadable. A visible root of a partial tree then reveals neither its hidden
    /// parent's caption (the existing reference rule) nor its id, and filters on the parent cannot probe hidden ids.
    /// </summary>
    private bool MaskedTreeParent(MemberDescriptor member) =>
        Root.Hierarchy is not null && ReferenceEquals(member, Root.HierarchyParent)
        && Permissions.Owner.For(Root).ReadPredicate is not ConstantNode { Value: true };

    /// <summary>A tree node of <paramref name="entity"/> whose current row is <paramref name="alias"/> (the root, a collection element
    /// or a reference join's target, whose read predicate may itself use tree criteria).</summary>
    private string Tree(HierarchyNode node, EntityDescriptor entity, string alias, EntityPermissions? user)
    {
        var subject = TreeCriteria.Resolve(Resolver, entity, node, user);
        var tree = subject.Tree;
        var treePermissions = Permissions.Owner.For(tree);
        var read = user is null ? ConstantNode.True : treePermissions.ReadPredicate;
        if (read is ConstantNode { Value: false })
        {
            if (node.Where is not null) CriteriaWalker.Validate(Resolver, tree, node.Where, treePermissions, Context);
            return Dialect.Literal(false);
        }
        if (subject.Reference is null) return Relation(alias, node, tree, treePermissions, read, user is not null);

        // A reference subject: the referenced row (same tenant, readable in user mode) must stand in the relation.
        var s = new SqlQueryBuilder(this, tree, treePermissions);
        var where = new List<string>
        {
            Column(s.Alias, TenantColumn) + " = " + Column(alias, TenantColumn),
            Column(s.Alias, tree.Key!) + " = " + Column(alias, subject.Reference),
        };
        if (read is not ConstantNode) where.Add(s.Compile(read, tree, s.Alias, null, allowReferences: true));
        where.Add(Relation(s.Alias, node, tree, treePermissions, read, user is not null));
        return "EXISTS (SELECT 1" + s.From() + " WHERE " + string.Join(" AND ", where) + ")";
    }

    /// <summary>The relation between the row <paramref name="subject"/> (an alias over the tree entity) and the anchor(s).</summary>
    private string Relation(string subject, HierarchyNode node, EntityDescriptor tree, EntityPermissions treePermissions,
        CriteriaNode read, bool userMode)
    {
        var a = new SqlQueryBuilder(this, tree, treePermissions);
        var key = tree.Key!;
        var path = Column(subject, HierarchyDescriptor.PathColumn);
        var subjectId = Column(subject, key);
        var anchorPath = Column(a.Alias, HierarchyDescriptor.PathColumn);
        var anchorId = Column(a.Alias, key);
        var where = new List<string> { Column(a.Alias, TenantColumn) + " = " + Column(subject, TenantColumn) };
        if (node.Where is null) where.Add(anchorId + " = " + Param(TypedValue.Guid(TreeCriteria.AnchorId(node)), key));
        else where.Add(a.Compile(node.Where, tree, a.Alias, userMode ? treePermissions : null, allowReferences: true));
        if (read is not ConstantNode) where.Add(a.Compile(read, tree, a.Alias, null, allowReferences: true));
        switch (node.Operator)
        {
            case HierarchyOperator.ChildOf:
                where.Add(anchorId + " = " + Column(subject, tree.HierarchyParent!));
                break;
            case HierarchyOperator.AncestorOf:
                where.Add(subjectId + " = ANY (" + PathIds(anchorPath) + ")");
                if (!node.OrSelf) where.Add(anchorId + " <> " + subjectId);
                break;
            case HierarchyOperator.DescendantOf when node.Where is null:
                // One anchor: a range over the subject's path (index scan); an unmaintained ('') anchor path matches nothing.
                where.Add(anchorPath + " <> ''");
                where.Add(path + (node.OrSelf ? " >= " : " > ") + anchorPath + " COLLATE \"C\"");
                where.Add(path + " < (left(" + anchorPath + ", -1) || '0') COLLATE \"C\"");
                break;
            default:
                // Anchors by criteria: the subject's ancestors are the ids in its path (primary-key lookups).
                where.Add(anchorId + " = ANY (" + PathIds(path) + ")");
                if (!node.OrSelf) where.Add(anchorId + " <> " + subjectId);
                break;
        }
        return "EXISTS (SELECT 1" + a.From() + " WHERE " + string.Join(" AND ", where) + ")";
    }

    /// <summary>
    /// <c>EXISTS</c> a child of the current row the caller may read (same tenant, parent member = this row, the entity's read predicate):
    /// tree levels' <c>$hasChildren</c>. Unreadable children never count.
    /// </summary>
    public string HasChildren()
    {
        var c = new SqlQueryBuilder(this, Root, Permissions);
        var where = new List<string>
        {
            Column(c.Alias, TenantColumn) + " = " + Column(Alias, TenantColumn),
            Column(c.Alias, Root.HierarchyParent!) + " = " + Column(Alias, Root.Key!),
        };
        var read = Permissions.ReadPredicate;
        if (read is ConstantNode { Value: false }) return Dialect.Literal(false);
        if (read is not ConstantNode) where.Add(c.Compile(read, Root, c.Alias, null, allowReferences: true));
        return "EXISTS (SELECT 1" + c.From() + " WHERE " + string.Join(" AND ", where) + ")";
    }

    /// <summary>
    /// <c>(SELECT ids(n.tree_path) FROM table AS n WHERE same tenant AND n.id = $id AND read(n))</c>: the path ids of one node the caller
    /// may read (NULL when it is missing or unreadable).
    /// </summary>
    public string NodePathIds(Guid id)
    {
        var n = new SqlQueryBuilder(this, Root, Permissions);
        var where = new List<string>
        {
            Column(n.Alias, TenantColumn) + " = " + Column(Alias, TenantColumn),
            Column(n.Alias, Root.Key!) + " = " + Param(TypedValue.Guid(id), Root.Key),
        };
        var read = Permissions.ReadPredicate;
        if (read is not ConstantNode { Value: true }) where.Add(read is ConstantNode ? Dialect.Literal(false) : n.Compile(read, Root, n.Alias, null, allowReferences: true));
        return "SELECT " + PathIds(Column(n.Alias, HierarchyDescriptor.PathColumn)) + n.From() + " WHERE " + string.Join(" AND ", where);
    }

    /// <summary>The ids of a path as <c>uuid[]</c> (root first, the node itself last).</summary>
    public static string PathIds(string path) => "string_to_array(btrim(" + path + ", '/'), '/')::uuid[]";
}
