using System.Text;
using Keel.Criteria;
using Keel.Metadata;
using Keel.Runtime.Query;
using Keel.Runtime.Security;

namespace Keel.Runtime.Sql;

/// <summary>
/// Per-statement state: parameters (numbered in creation order), reference joins and criteria compilation.
/// <para>Two kinds of reference joins exist, never shared: a <em>client</em> join (projection, sort, group, client filters) carries the
/// TARGET's read predicate in its ON clause, so references the caller may not read project NULL and cannot be used to filter, sort or
/// group on hidden data; a <em>trusted</em> join (permission predicates and other system-mode criteria) has no target read predicate, so
/// permission criteria are evaluated over the true data — an object deny over "Category.Code" still matches when the caller cannot read
/// the category, and a null-check allow does not match a hidden target. The NULL a trusted join yields means a NULL foreign key.</para>
/// </summary>
internal sealed partial class SqlQueryBuilder
{
    public const string RootAlias = "t";
    public const string TenantColumn = "tenant_id";

    private readonly List<SqlParameterSpec> _parameters;
    private readonly List<Join> _joins = [];
    /// <summary>Shared by a statement's root builder and its subquery scopes: [0] the alias counter, [1] the per-row business-time branches
    /// compiled so far (<see cref="MaxStatementBranches"/>).</summary>
    private readonly int[] _scopes;

    /// <summary>Most parameters of one compiled statement; more is rejected as too complex (400) before it reaches the database.</summary>
    public const int MaxParameters = 30000;

    private sealed record Join(MemberDescriptor Reference, EntityDescriptor Target, string Alias, string On, bool Trusted);

    public SqlQueryBuilder(ISqlDialect dialect, FieldResolver resolver, EntityDescriptor root, EntityPermissions permissions, CriteriaContext context)
    {
        Dialect = dialect;
        Resolver = resolver;
        Root = root;
        Permissions = permissions;
        Context = context;
        _parameters = [];
        _scopes = [0, 0];
    }

    /// <summary>A subquery scope over <paramref name="root"/> (collection criteria): own alias and joins, the statement's parameters.</summary>
    private SqlQueryBuilder(SqlQueryBuilder outer, EntityDescriptor root, EntityPermissions permissions)
    {
        Dialect = outer.Dialect;
        Resolver = outer.Resolver;
        Root = root;
        Permissions = permissions;
        Context = outer.Context;
        _parameters = outer._parameters;
        _scopes = outer._scopes;
        Alias = "c" + (++_scopes[0]).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Alias of <see cref="Root"/>: <see cref="RootAlias"/> for a statement, <c>c{n}</c> for a collection subquery.</summary>
    public string Alias { get; } = RootAlias;

    public ISqlDialect Dialect { get; }
    public FieldResolver Resolver { get; }
    public EntityDescriptor Root { get; }
    public EntityPermissions Permissions { get; }
    /// <summary>The criteria context; per-row business time swaps it for the duration of one branch.</summary>
    public CriteriaContext Context { get; private set; }
    public IReadOnlyList<SqlParameterSpec> Parameters => _parameters;
    public bool HasJoins => _joins.Count > 0;

    public string Param(TypedValue value, MemberDescriptor? member, bool nullable = false)
    {
        var ordinal = _parameters.Count + 1;
        if (ordinal > MaxParameters) throw new KeelQueryException("Query too complex: too many values and conditions; simplify the filter.");
        _parameters.Add(new SqlParameterSpec(Dialect.ParameterName(ordinal), ordinal, value.Type, value));
        return Dialect.Placeholder(ordinal, value.Type, member, nullable);
    }

    public string Column(string alias, string column) => alias + "." + Dialect.Quote(column);
    public string Column(string alias, MemberDescriptor member) => Column(alias, member.Column);

    /// <summary><c>t."tenant_id" = $n</c> (always the first parameter when called first).</summary>
    public string TenantPredicate(string? alias = null) =>
        Column(alias ?? Alias, TenantColumn) + " = " + Param(TypedValue.Guid(Context.TenantId), null);

    /// <summary>SQL expression of a resolved field of the root entity as the caller sees it (client join for a reference path).</summary>
    public string Expression(ResolvedField field) => Expression(field, trusted: false);

    /// <summary>The expression a user-facing sort orders <paramref name="field"/> by: text under <see cref="CriteriaContext.SortCollation"/>
    /// (when set and the dialect has collations), anything else as is.</summary>
    public string SortExpression(ResolvedField field) => SortExpression(Expression(field), field.DataType);

    /// <summary><paramref name="expression"/> of <paramref name="type"/> under the sort collation (text only).</summary>
    public string SortExpression(string expression, DataType type) =>
        type == DataType.String && Context.SortCollation is { } collation ? Dialect.Collate(expression, collation) : expression;

    /// <summary>SQL expression of a resolved field; a reference path registers the client or the trusted join of its reference.</summary>
    private string Expression(ResolvedField field, bool trusted)
    {
        if (!field.IsReference)
            return !trusted && MaskedTreeParent(field.Root) ? Column(JoinFor(field.Root, Root, false).Alias, Root.Key!) : Column(Alias, field.Root);
        return Column(JoinFor(field.Root, field.Target!, trusted).Alias, field.TargetMember!);
    }

    private Join JoinFor(MemberDescriptor reference, EntityDescriptor target, bool trusted)
    {
        foreach (var j in _joins)
            if (ReferenceEquals(j.Reference, reference) && j.Trusted == trusted) return j;
        var alias = (Alias == RootAlias ? "j" : Alias + "j") + (_joins.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var targetKey = target.Key ?? throw new InvalidOperationException($"Reference target '{target.Id}' has no key.");
        var on = new StringBuilder()
            .Append(Column(alias, TenantColumn)).Append(" = ").Append(Column(Alias, TenantColumn))
            .Append(" AND ").Append(Column(alias, targetKey)).Append(" = ").Append(Column(Alias, reference));
        var targetRead = Permissions.Owner.For(target).ReadPredicate;
        if (!trusted && targetRead is not ConstantNode { Value: true })
            on.Append(" AND ").Append(Compile(targetRead, target, alias, null, allowReferences: false));
        var join = new Join(reference, target, alias, on.ToString(), trusted);
        _joins.Add(join);
        return join;
    }

    /// <summary>Compiles a reference target's read predicate for <paramref name="alias"/> (system mode, no reference paths), as in joins.</summary>
    public string TargetReadCriteria(EntityDescriptor target, CriteriaNode read, string alias) =>
        Compile(read, target, alias, null, allowReferences: false);

    /// <summary><c>FROM schema.table AS t LEFT JOIN ...</c></summary>
    public string From(string? alias = null)
    {
        var sb = new StringBuilder(" FROM ").Append(Dialect.Table(Root)).Append(" AS ").Append(alias ?? Alias);
        foreach (var j in _joins)
            sb.Append(" LEFT JOIN ").Append(Dialect.Table(j.Target)).Append(" AS ").Append(j.Alias).Append(" ON ").Append(j.On);
        return sb.ToString();
    }

    /// <summary>Compiles a client filter (user mode: fields must be readable and filterable).</summary>
    public string UserCriteria(CriteriaNode node) => Compile(node, Root, Alias, Permissions, allowReferences: true);

    /// <summary>Compiles a permission predicate of the root entity (system mode, trusted joins: over true data). Returns null for TRUE.</summary>
    public string? PermissionCriteria(CriteriaNode predicate) =>
        predicate is ConstantNode { Value: true } ? null : Compile(predicate, Root, Alias, null, allowReferences: true);

    private string Compile(CriteriaNode node, EntityDescriptor entity, string alias, EntityPermissions? user, bool allowReferences)
    {
        if (node is PeriodNode or CompareNode or InNode or BetweenNode && PerRow(node, entity, out var zonePath))
            return PerRowCriteria(node, entity, alias, user, allowReferences, zonePath);
        switch (node)
        {
            case ConstantNode c:
                return Dialect.Literal(c.Value);
            case GroupNode g:
                if (g.Operands.Count == 0) return Dialect.Literal(g.Operator == GroupOperator.And);
                if (g.Operands.Count == 1) return Compile(g.Operands[0], entity, alias, user, allowReferences);
                var sep = g.Operator == GroupOperator.And ? " AND " : " OR ";
                var sb = new StringBuilder("(");
                for (var i = 0; i < g.Operands.Count; i++)
                {
                    if (i > 0) sb.Append(sep);
                    sb.Append(Compile(g.Operands[i], entity, alias, user, allowReferences));
                }
                return sb.Append(')').ToString();
            case NotNode n:
                return "NOT (" + Compile(n.Operand, entity, alias, user, allowReferences) + ")";
            case CompareNode c:
            {
                var f = Field(entity, c.Field, alias, user, allowReferences, out var expr);
                FieldResolver.CheckOperator(f, c.Operator);
                var value = OperandConverter.Convert(c.Value, f, Context);
                if (CriteriaWalker.IsPattern(c.Operator))
                {
                    var escaped = SqlText.EscapeLike(value.AsString);
                    var pattern = c.Operator switch
                    {
                        CompareOperator.Contains => "%" + escaped + "%",
                        CompareOperator.StartsWith => escaped + "%",
                        _ => "%" + escaped,
                    };
                    return Dialect.ILike(expr, Param(TypedValue.String(pattern), null));
                }
                return expr + " " + SqlOperator(c.Operator) + " " + Param(value, f.Leaf);
            }
            case InNode i:
            {
                var f = Field(entity, i.Field, alias, user, allowReferences, out var expr);
                FieldResolver.CheckSetOperator(f, between: false);
                var list = new StringBuilder(expr).Append(" IN (");
                for (var k = 0; k < i.Values.Count; k++)
                {
                    if (k > 0) list.Append(", ");
                    list.Append(Param(OperandConverter.Convert(i.Values[k], f, Context), f.Leaf));
                }
                return list.Append(')').ToString();
            }
            case BetweenNode b:
            {
                var f = Field(entity, b.Field, alias, user, allowReferences, out var expr);
                FieldResolver.CheckSetOperator(f, between: true);
                var low = Param(OperandConverter.Convert(b.Low, f, Context), f.Leaf);
                var high = Param(OperandConverter.Convert(b.High, f, Context), f.Leaf);
                return expr + " BETWEEN " + low + " AND " + high;
            }
            case PeriodNode p:
            {
                var f = Field(entity, p.Field, alias, user, allowReferences, out var expr);
                var (low, high) = PeriodRange.Resolve(p, f, Context);
                return "(" + expr + " >= " + Param(low, f.Leaf) + " AND " + expr + " < " + Param(high, f.Leaf) + ")";
            }
            case NullCheckNode n:
            {
                Field(entity, n.Field, alias, user, allowReferences, out var expr);
                return expr + (n.IsNull ? " IS NULL" : " IS NOT NULL");
            }
            case CollectionNode c:
                if (!ReferenceEquals(entity, Root) || alias != Alias)
                    throw new InvalidOperationException($"Collection criteria of '{entity.Id}' are not supported inside a reference join.");
                return Collection(c, user is not null);
            case HierarchyNode h:
                return Tree(h, entity, alias, user);
            case RelationNode r:
                return Related(r, entity, alias, user);
            case InSetNode s:
                return Compile(CriteriaWalker.InSet(s, entity, Context), entity, alias, user, allowReferences);
            default:
                throw new KeelQueryException("Unsupported criteria node.");
        }
    }

    /// <summary>
    /// <c>EXISTS</c> / <c>NOT EXISTS .. IS NOT TRUE</c> / <c>(SELECT count(*) ..) op $n</c> over the elements of a collection of the current
    /// row: same tenant, linked to this row (inverse reference, or the link table of a many-to-many collection), and readable by the
    /// caller (the element's read predicate, compiled in the subquery with its own reference joins). Elements the caller cannot read never
    /// match, so the result cannot reveal hidden objects.
    /// </summary>
    private string Collection(CollectionNode node, bool userMode)
    {
        var (collection, element) = Resolver.ResolveCollection(Root, node.Collection, userMode ? Permissions : null);
        CriteriaWalker.CheckCount(node);
        var elementPermissions = Permissions.Owner.For(element);
        var read = elementPermissions.ReadPredicate;
        if (read is ConstantNode { Value: false })
        {
            // Nothing readable: validate the nested criteria like SQL would, then fold to the empty-collection answer.
            if (node.Where is not null) CriteriaWalker.Validate(Resolver, element, node.Where, userMode ? elementPermissions : null, Context);
            return node.Operator switch
            {
                CollectionOperator.Any => Dialect.Literal(false),
                CollectionOperator.All => Dialect.Literal(true),
                _ => Dialect.Literal(CompareCount(0, node.CountOperator, node.Count)),
            };
        }
        var sub = new SqlQueryBuilder(this, element, elementPermissions);
        var where = sub.ElementScope(this, collection, read);
        string? condition = node.Where is null ? null
            : sub.Compile(node.Where, element, sub.Alias, userMode ? elementPermissions : null, allowReferences: true);
        if (node.Operator == CollectionOperator.All) where.Add("(" + condition + ") IS NOT TRUE");
        else if (condition is not null) where.Add(condition);
        var body = sub.From() + " WHERE " + string.Join(" AND ", where) + ")";
        return node.Operator switch
        {
            CollectionOperator.Any => "EXISTS (SELECT 1" + body,
            CollectionOperator.All => "NOT EXISTS (SELECT 1" + body,
            _ => "(SELECT count(*)" + body + " " + SqlOperator(node.CountOperator) + " " + Param(TypedValue.Int64(node.Count), null),
        };
    }

    /// <summary>
    /// Conditions of a collection subquery scope (<c>this</c>) over the elements of <paramref name="outer"/>'s current row: same tenant,
    /// linked to the row (inverse reference or link table) and, unless TRUE, the element's <paramref name="read"/> predicate.
    /// </summary>
    private List<string> ElementScope(SqlQueryBuilder outer, CollectionDescriptor collection, CriteriaNode read)
    {
        var ownerKey = outer.Root.Key ?? throw new KeelQueryException($"'{outer.Root.Caption}' has no key.");
        var elementKey = Root.Key ?? throw new KeelQueryException($"'{Root.Caption}' has no key.");
        var where = new List<string> { Column(Alias, TenantColumn) + " = " + Column(outer.Alias, TenantColumn) };
        if (collection.Link is { } link)
        {
            var l = Alias + "l";
            where.Add("EXISTS (SELECT 1 FROM " + LinkTable(link) + " AS " + l + " WHERE "
                + Column(l, TenantColumn) + " = " + Column(outer.Alias, TenantColumn) + " AND " + Column(l, link.OwnerColumn) + " = "
                + Column(outer.Alias, ownerKey) + " AND " + Column(l, link.TargetColumn) + " = " + Column(Alias, elementKey) + ")");
        }
        else
        {
            var inverse = Root.FindMember(collection.InverseMember!)!;
            where.Add(Column(Alias, inverse) + " = " + Column(outer.Alias, ownerKey));
        }
        if (read is ConstantNode { Value: false }) where.Add(Dialect.Literal(false));
        else if (read is not ConstantNode) where.Add(Compile(read, Root, Alias, null, allowReferences: true));
        return where;
    }

    public string LinkTable(LinkTableDescriptor link) => Dialect.Quote(link.Schema) + "." + Dialect.Quote(link.Table);

    /// <summary>
    /// <c>(SELECT count(*) FROM element WHERE tenant AND linked to the current row AND element read predicate)</c>: the number of
    /// elements of <paramref name="collection"/> the caller can read (detail view <c>$counts</c>).
    /// </summary>
    public string CollectionCount(CollectionDescriptor collection, EntityDescriptor element)
    {
        var elementPermissions = Permissions.Owner.For(element);
        var sub = new SqlQueryBuilder(this, element, elementPermissions);
        var where = sub.ElementScope(this, collection, elementPermissions.ReadPredicate);
        return "(SELECT count(*)" + sub.From() + " WHERE " + string.Join(" AND ", where) + ")";
    }

    /// <summary>
    /// Restricts the root (an element entity) to the elements of one owner object: <c>t.inverse = $owner</c>, or for a many-to-many
    /// collection <c>EXISTS (SELECT 1 FROM link AS tl WHERE tl.tenant_id = t.tenant_id AND tl.owner = $owner AND tl.target = t.id)</c>.
    /// </summary>
    public string OwnerScope(CollectionDescriptor collection, Guid ownerId)
    {
        var elementKey = Root.Key ?? throw new KeelQueryException($"'{Root.Caption}' has no key.");
        if (collection.Link is { } link)
        {
            var l = Alias + "l";
            return "EXISTS (SELECT 1 FROM " + LinkTable(link) + " AS " + l + " WHERE " + Column(l, TenantColumn) + " = " + Column(Alias, TenantColumn)
                + " AND " + Column(l, link.OwnerColumn) + " = " + Param(TypedValue.Guid(ownerId), null) + " AND "
                + Column(l, link.TargetColumn) + " = " + Column(Alias, elementKey) + ")";
        }
        var inverse = Root.FindMember(collection.InverseMember!)!;
        return Column(Alias, inverse) + " = " + Param(TypedValue.Guid(ownerId), inverse);
    }

    /// <summary><paramref name="count"/> compared with <paramref name="value"/> (count criteria; shared with the evaluator).</summary>
    public static bool CompareCount(long count, CompareOperator op, long value) => op switch
    {
        CompareOperator.Eq => count == value,
        CompareOperator.Ne => count != value,
        CompareOperator.Lt => count < value,
        CompareOperator.Le => count <= value,
        CompareOperator.Gt => count > value,
        CompareOperator.Ge => count >= value,
        _ => throw new KeelQueryException($"Operator '{FieldResolver.OperatorName(op)}' is not supported for a count."),
    };

    private ResolvedField Field(EntityDescriptor entity, string path, string alias, EntityPermissions? user, bool allowReferences, out string expr)
    {
        var f = Resolver.Resolve(entity, path, user, FieldUsage.Filter);
        if (f.IsReference)
        {
            if (!allowReferences || !ReferenceEquals(entity, Root))
                throw new InvalidOperationException(
                    $"Permission criteria of '{entity.Id}' use the reference path '{path}', which is not supported inside a reference join.");
            // Client criteria see the caller's view of the target; system-mode criteria (permission predicates) the true data.
            expr = Expression(f, trusted: user is null);
        }
        else
        {
            expr = user is not null && ReferenceEquals(entity, Root) && alias == Alias && MaskedTreeParent(f.Root)
                ? Expression(f, trusted: false)
                : Column(alias, f.Root);
        }
        return f;
    }

    public static string SqlOperator(CompareOperator op) => op switch
    {
        CompareOperator.Eq => "=",
        CompareOperator.Ne => "<>",
        CompareOperator.Lt => "<",
        CompareOperator.Le => "<=",
        CompareOperator.Gt => ">",
        CompareOperator.Ge => ">=",
        _ => throw new ArgumentOutOfRangeException(nameof(op)),
    };
}
