using System.Globalization;
using System.Text;
using Keel.Criteria;
using Keel.Metadata;
using Keel.Query;
using Keel.Runtime.Query;
using Keel.Runtime.Security;
using Keel.Security;

namespace Keel.Runtime.Sql;

/// <summary>What a session load reads (see <see cref="SqlCompiler.BuildSessionLoad"/>).</summary>
public sealed class SessionLoad
{
    /// <summary>One object by key.</summary>
    public Guid? Id { get; init; }
    /// <summary>Several objects by key (at most <see cref="SqlCompilerOptions.MaxTake"/>).</summary>
    public IReadOnlyList<Guid>? Ids { get; init; }
    /// <summary>Trusted server criteria (system mode: any member may be used; reference paths see readable targets only).</summary>
    public CriteriaNode? Filter { get; init; }
    public IReadOnlyList<SortSpec> Sort { get; init; } = [];
    public int Take { get; init; } = 100;
    /// <summary>Keyset paging on the key (requires an empty <see cref="Sort"/>): rows with key &gt; this value.</summary>
    public Guid? AfterKey { get; init; }
    /// <summary>Read, Write or Delete: the rows must also satisfy the caller's predicate of this operation.</summary>
    public Operations Operation { get; init; } = Operations.Read;
    /// <summary>Lock the loaded rows until the transaction ends (<c>FOR UPDATE OF t</c>).</summary>
    public bool Lock { get; init; }
    /// <summary>Extra boolean columns <c>$flag{i}</c> (trusted criteria, e.g. action TargetCriteria); NULL counts as false.</summary>
    public IReadOnlyList<CriteriaNode> Flags { get; init; } = [];
    /// <summary>Only the elements of one owner's collection (inverse reference or many-to-many link).</summary>
    public CollectionScope? Scope { get; init; }
}

public sealed partial class SqlCompiler
{
    /// <summary>Name of the i-th extra boolean column of <see cref="BuildGetForView"/> / <see cref="BuildSessionLoad"/>.</summary>
    public static string FlagColumn(int index) => "$flag" + index.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Loads whole objects for a <c>KeelSession</c>: every member (unreadable ones marked internal: server code sees the full object,
    /// clients only what they may read), then <see cref="CanWriteColumn"/>, <see cref="CanDeleteColumn"/>,
    /// <see cref="VersionColumn"/> and the <see cref="SessionLoad.Flags"/>. WHERE: tenant AND read predicate AND the predicate of <see cref="SessionLoad.Operation"/>
    /// AND the trusted filter. ORDER BY sort + key, LIMIT take, optional row lock.
    /// </summary>
    public SqlCommandSpec BuildSessionLoad(EntityDescriptor entity, SessionLoad load, EntityPermissions permissions, CriteriaContext context)
    {
        var key = entity.Key ?? throw new NotSupportedException($"'{entity.Id}' has no key (telemetry cannot be loaded into a session).");
        if (!Dialect.SupportsMutations) throw new NotSupportedException($"{Dialect.Name} does not support sessions.");
        if (load.AfterKey is not null && load.Sort.Count > 0)
            throw new ArgumentException("Keyset paging (AfterKey) requires the default key order.", nameof(load));
        var b = Begin(entity, permissions, context);
        var where = new List<string> { b.TenantPredicate() };
        if (load.Id is { } id) where.Add(b.Column(SqlQueryBuilder.RootAlias, key) + " = " + b.Param(TypedValue.Guid(id), key));
        if (load.Ids is { } ids)
        {
            if (ids.Count == 0) where.Add(Dialect.Literal(false));
            else where.Add(b.Column(SqlQueryBuilder.RootAlias, key) + " IN (" + string.Join(", ", ids.Select(x => b.Param(TypedValue.Guid(x), key))) + ")");
        }
        if (load.Scope is { } scope) where.Add(ScopePredicate(b, entity, scope));
        if (load.AfterKey is { } after) where.Add(b.Column(SqlQueryBuilder.RootAlias, key) + " > " + b.Param(TypedValue.Guid(after), key));

        var operation = load.Operation switch
        {
            Operations.Read => ConstantNode.True,
            Operations.Write => permissions.WritePredicate,
            Operations.Delete => permissions.DeletePredicate,
            _ => throw new ArgumentException("Operation must be Read, Write or Delete.", nameof(load)),
        };
        foreach (var guard in Guard(b, operation, permissions.ReadPredicate)) where.Add(guard);
        if (load.Filter is not null && b.PermissionCriteria(load.Filter) is { } filter) where.Add(filter);

        var columns = entity.Members
            .Select(m => new SqlColumn(m.Name, m.DataType, SqlColumnKind.Member, m, IsInternal: !permissions.CanReadMember(m.Index))).ToList();
        var select = new StringBuilder().AppendJoin(", ", columns.Select(c => b.Column(SqlQueryBuilder.RootAlias, c.Member!)));
        select.Append(", ").Append(CapabilityExpression(b, permissions.CanWrite, permissions.WritePredicate));
        columns.Add(new SqlColumn(CanWriteColumn, DataType.Boolean, SqlColumnKind.Capability, null, IsInternal: true));
        select.Append(", ").Append(CapabilityExpression(b, permissions.CanDelete, permissions.DeletePredicate));
        columns.Add(new SqlColumn(CanDeleteColumn, DataType.Boolean, SqlColumnKind.Capability, null, IsInternal: true));
        select.Append(", ").Append(RowVersion(SqlQueryBuilder.RootAlias));
        columns.Add(VersionSqlColumn());
        for (var i = 0; i < load.Flags.Count; i++)
        {
            select.Append(", ").Append(FlagExpression(b, load.Flags[i]));
            columns.Add(new SqlColumn(FlagColumn(i), DataType.Boolean, SqlColumnKind.Capability, null, IsInternal: true));
        }

        var order = new List<string>();
        foreach (var s in load.Sort)
        {
            var f = Resolver.Resolve(entity, s.Field, null, FieldUsage.Sort);
            order.Add(OrderItem(b.Expression(f), s.Descending, f.IsNullable));
        }
        order.Add(OrderItem(b.Column(SqlQueryBuilder.RootAlias, key), false, false));
        var take = Math.Clamp(load.Take, 1, SqlCompilerOptions.MaxTake);
        var sql = new StringBuilder("SELECT ").Append(select).Append(b.From())
            .Append(" WHERE ").AppendJoin(" AND ", where)
            .Append(" ORDER BY ").AppendJoin(", ", order)
            .Append(" LIMIT ").Append(take.ToString(CultureInfo.InvariantCulture));
        // Tree entities lock rows they update FOR NO KEY UPDATE (keys never change): a concurrent move's foreign-key check on this row
        // (KEY SHARE) must not wait for it while this transaction waits for that move's tree lock.
        if (load.Lock)
            sql.Append(entity.Hierarchy is not null && load.Operation != Operations.Delete ? " FOR NO KEY UPDATE OF " : " FOR UPDATE OF ")
                .Append(SqlQueryBuilder.RootAlias);
        return new SqlCommandSpec { Sql = sql.ToString(), Parameters = b.Parameters, Columns = columns, Limit = take };
    }

    /// <summary>
    /// Tenant-scoped uniqueness probe (system mode, no permission predicates: a unique index spans the whole tenant):
    /// <c>SELECT EXISTS (SELECT 1 FROM table WHERE tenant AND m1 = $ AND .. AND key &lt;&gt; self)</c>. Only existence is returned,
    /// never the conflicting object.
    /// </summary>
    public SqlCommandSpec BuildUniqueProbe(EntityDescriptor entity, IReadOnlyList<(MemberDescriptor Member, TypedValue Value)> values,
        Guid self, CriteriaContext context)
    {
        var key = entity.Key ?? throw new NotSupportedException($"'{entity.Id}' has no key.");
        var b = new SqlQueryBuilder(Dialect, Resolver, entity, SystemPermissions.For(Registry).For(entity), context);
        var where = new List<string> { b.TenantPredicate() };
        foreach (var (m, v) in values) where.Add(b.Column(SqlQueryBuilder.RootAlias, m) + " = " + b.Param(v, m));
        where.Add(b.Column(SqlQueryBuilder.RootAlias, key) + " <> " + b.Param(TypedValue.Guid(self), key));
        var sql = "SELECT EXISTS (SELECT 1" + b.From() + " WHERE " + string.Join(" AND ", where) + ")";
        return new SqlCommandSpec
        {
            Sql = sql, Parameters = b.Parameters, Limit = 1,
            Columns = [new SqlColumn("exists", DataType.Boolean, SqlColumnKind.Member, null)],
        };
    }

    private string CapabilityExpression(SqlQueryBuilder b, bool allowed, CriteriaNode predicate) =>
        !allowed ? Dialect.Literal(false)
        : b.PermissionCriteria(predicate) is { } guard ? "COALESCE((" + guard + "), " + Dialect.Literal(false) + ")"
        : Dialect.Literal(true);

    private string FlagExpression(SqlQueryBuilder b, CriteriaNode criteria) =>
        b.PermissionCriteria(criteria) is { } compiled ? "COALESCE((" + compiled + "), " + Dialect.Literal(false) + ")" : Dialect.Literal(true);
}
