using System.Text;
using Keel.Criteria;
using Keel.Metadata;
using Keel.Runtime.Data;
using Keel.Runtime.Query;
using Keel.Runtime.Security;

namespace Keel.Runtime.Sql;

public sealed partial class SqlCompiler
{
    public SqlCommandSpec BuildInsert(EntityBody body, EntityPermissions permissions, CriteriaContext context) =>
        BuildInsert(body.Entity, body.ToTypedValues(), body.Present, permissions, context);

    /// <summary>
    /// <c>INSERT (tenant_id, present members) VALUES (...) RETURNING readable members</c> (RETURNING only where supported).
    /// <paramref name="values"/>/<paramref name="present"/> are indexed by member index; the key (if any) must be present.
    /// Requires Create; every present member must be creatable (member write denies apply).
    /// </summary>
    public SqlCommandSpec BuildInsert(EntityDescriptor entity, IReadOnlyList<TypedValue> values, IReadOnlyList<bool> present,
        EntityPermissions permissions, CriteriaContext context, MutationOptions? options = null)
    {
        CheckShape(entity, values, present);
        if (!permissions.CanCreate)
            throw KeelForbiddenException.For(I18n.MessageCodes.ForbiddenCreate, entity);
        if (entity.Key is { } key && (!present[key.Index] || values[key.Index].IsNull))
            throw new ArgumentException("The key value must be supplied (generate Guid.CreateVersion7() when absent).", nameof(values));

        var b = Begin(entity, permissions, context);
        var names = new List<string> { Dialect.Quote(SqlQueryBuilder.TenantColumn) };
        var placeholders = new List<string> { b.Param(TypedValue.Guid(context.TenantId), null) };
        foreach (var m in entity.Members)
        {
            if (!present[m.Index]) continue;
            if (!permissions.CanCreateMember(m.Index) && options?.IsTrusted(m.Index) != true)
                throw KeelForbiddenException.ForMember(I18n.MessageCodes.ForbiddenMember, m);
            var v = CheckValue(m, values[m.Index]);
            names.Add(Dialect.Quote(m.Column));
            placeholders.Add(b.Param(v, m, nullable: m.IsNullable));
        }

        var sql = new StringBuilder("INSERT INTO ").Append(Dialect.Table(entity))
            .Append(" (").AppendJoin(", ", names).Append(") VALUES (").AppendJoin(", ", placeholders).Append(')');
        var columns = new List<SqlColumn>();
        IReadOnlyList<CriteriaNode> scope = [];
        if (Dialect.SupportsReturning)
        {
            columns = ReturnedColumns(entity, permissions, options);
            scope = InsertScope(permissions);
            AddPredicateColumns(entity, columns, scope);
            sql.Append(" RETURNING ").AppendJoin(", ", columns.Select(c => Dialect.Quote(c.Member!.Column)));
            if (Dialect.SupportsMutations)
            {
                sql.Append(", ").Append(RowVersion(null));
                columns.Add(VersionSqlColumn());
            }
        }
        return new SqlCommandSpec
        {
            Sql = sql.ToString(), Parameters = b.Parameters, Columns = columns, ScopeChecks = scope,
            ReferenceCheck = Dialect.SupportsMutations ? BuildReferenceCheck(entity, values, present, permissions, context) : null,
        };
    }

    /// <summary>
    /// Object scope a new row must satisfy: the write predicate when the caller's writes are object-restricted (no type-level Write
    /// allow, or object Write denies), and the read predicate when reads are object-restricted. A constant predicate adds no check:
    /// TRUE is unrestricted, FALSE means the role set has no grant at all for that operation (a create-only role is limited by
    /// Create alone — it cannot read or change the object afterwards anyway).
    /// </summary>
    private static List<CriteriaNode> InsertScope(EntityPermissions permissions)
    {
        var scope = new List<CriteriaNode>(2);
        if (permissions.WritePredicate is not ConstantNode) scope.Add(permissions.WritePredicate);
        if (permissions.ReadPredicate is not ConstantNode && !Equals(permissions.ReadPredicate, permissions.WritePredicate))
            scope.Add(permissions.ReadPredicate);
        return scope;
    }

    /// <summary>Adds (internal) RETURNING columns for every root member <paramref name="predicates"/> use, for the executor's re-check.</summary>
    private void AddPredicateColumns(EntityDescriptor entity, List<SqlColumn> columns, IEnumerable<CriteriaNode> predicates)
    {
        foreach (var predicate in predicates)
        foreach (var path in CriteriaWalker.Fields(predicate))
        {
            var root = Resolver.Resolve(entity, path, null, FieldUsage.Filter).Root;
            if (!columns.Exists(c => ReferenceEquals(c.Member, root)))
                columns.Add(new SqlColumn(root.Name, root.DataType, SqlColumnKind.Member, root, IsInternal: true));
        }
    }

    /// <summary>
    /// <c>SELECT (EXISTS (SELECT 1 FROM target AS r1 WHERE r1.tenant_id = $1 AND r1.id = $2 AND targetRead)) AND ..</c> for every
    /// reference member present in the body with a non-null value whose target is object-restricted for the caller. A target the
    /// caller cannot read at all compiles to FALSE. Missing targets are left to the foreign key (same 400 message), so null is
    /// returned when every supplied target is readable without restriction.
    /// </summary>
    private SqlCommandSpec? BuildReferenceCheck(EntityDescriptor entity, IReadOnlyList<TypedValue> values, IReadOnlyList<bool> present,
        EntityPermissions permissions, CriteriaContext context)
    {
        SqlQueryBuilder? b = null;
        string? tenant = null;
        var checks = new List<string>();
        foreach (var m in entity.Members)
        {
            if (m.ReferenceEntityId is null || !present[m.Index] || values[m.Index].IsNull) continue;
            var target = Registry.Get(m.ReferenceEntityId);
            var read = permissions.Owner.For(target).ReadPredicate;
            if (read is ConstantNode { Value: true }) continue;
            b ??= Begin(entity, permissions, context);
            tenant ??= b.Param(TypedValue.Guid(context.TenantId), null);
            if (read is ConstantNode { Value: false })
            {
                checks.Add(Dialect.Literal(false));
                continue;
            }
            var alias = "r" + (checks.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var key = target.Key ?? throw new InvalidOperationException($"Reference target '{target.Id}' has no key.");
            checks.Add("EXISTS (SELECT 1 FROM " + Dialect.Table(target) + " AS " + alias + " WHERE "
                + b.Column(alias, SqlQueryBuilder.TenantColumn) + " = " + tenant + " AND " + b.Column(alias, key) + " = "
                + b.Param(values[m.Index], key) + " AND " + b.TargetReadCriteria(target, read, alias) + ")");
        }
        if (b is null) return null;
        return new SqlCommandSpec
        {
            Sql = "SELECT " + string.Join(" AND ", checks.Select(c => "(" + c + ")")),
            Parameters = b.Parameters,
            Columns = [new SqlColumn("ok", DataType.Boolean, SqlColumnKind.Member, null)],
            Limit = 1,
        };
    }

    public SqlCommandSpec BuildUpdate(EntityBody body, Guid id, EntityPermissions permissions, CriteriaContext context) =>
        BuildUpdate(body.Entity, id, body.ToTypedValues(), body.Present, permissions, context);

    /// <summary>
    /// <c>UPDATE .. SET present members WHERE tenant AND id AND WritePredicate AND ReadPredicate RETURNING readable members</c>.
    /// Zero affected rows means 404 (missing, not readable or not writable — indistinguishable on purpose). The new row must still
    /// satisfy the write and (object-restricted) read predicates (<see cref="SqlCommandSpec.ScopeChecks"/>, re-checked by the executor).
    /// </summary>
    public SqlCommandSpec BuildUpdate(EntityDescriptor entity, Guid id, IReadOnlyList<TypedValue> values, IReadOnlyList<bool> present,
        EntityPermissions permissions, CriteriaContext context, MutationOptions? options = null)
    {
        CheckShape(entity, values, present);
        var key = MutableKey(entity);
        if (!permissions.CanWrite)
            throw KeelForbiddenException.For(I18n.MessageCodes.ForbiddenWrite, entity);

        var b = Begin(entity, permissions, context);
        var tenant = b.Param(TypedValue.Guid(context.TenantId), null);
        var idParam = b.Param(TypedValue.Guid(id), key);
        var guard = Guard(b, permissions.WritePredicate, permissions.ReadPredicate);
        if (options?.ExpectedVersion is { } version) guard.Add(RowVersion("t") + " = " + b.Param(TypedValue.Int64(version), null));

        var set = new List<string>();
        foreach (var m in entity.Members)
        {
            if (!present[m.Index]) continue;
            if (m.IsKey || (!permissions.CanWriteMember(m.Index) && options?.IsTrusted(m.Index) != true))
                throw KeelForbiddenException.ForMember(I18n.MessageCodes.ForbiddenMember, m);
            set.Add(Dialect.Quote(m.Column) + " = " + b.Param(CheckValue(m, values[m.Index]), m, nullable: m.IsNullable));
        }
        if (set.Count == 0)
            throw new KeelQueryException("No fields to update.");

        var columns = ReturnedColumns(entity, permissions, options);
        // Post-check support: every root member the write and read predicates depend on is returned (internal when unreadable),
        // so the executor can re-evaluate them on the NEW row and roll back updates that leave the write scope — or the read scope
        // (e.g. handing an own object to another owner), exactly like an insert with the same values (InsertScope).
        var scope = new List<CriteriaNode>(2);
        if (permissions.WritePredicate is not ConstantNode { Value: true }) scope.Add(permissions.WritePredicate);
        if (permissions.ReadPredicate is not ConstantNode && !Equals(permissions.ReadPredicate, permissions.WritePredicate))
            scope.Add(permissions.ReadPredicate);
        AddPredicateColumns(entity, columns, scope);
        var (alias, where) = MutationWhere(b, key, tenant, idParam, guard);
        var sql = new StringBuilder("UPDATE ").Append(Dialect.Table(entity)).Append(" AS ").Append(alias)
            .Append(" SET ").AppendJoin(", ", set).Append(" WHERE ").Append(where)
            .Append(" RETURNING ").AppendJoin(", ", columns.Select(c => b.Column(alias, c.Member!)))
            .Append(", ").Append(RowVersion(alias));
        columns.Add(VersionSqlColumn());
        return new SqlCommandSpec
        {
            Sql = sql.ToString(), Parameters = b.Parameters, Columns = columns, ScopeChecks = scope,
            ReferenceCheck = BuildReferenceCheck(entity, values, present, permissions, context),
        };
    }

    /// <summary>
    /// <c>DELETE .. WHERE tenant AND id AND DeletePredicate AND ReadPredicate [AND xmin = $version]</c>. Zero affected rows means 404
    /// (or, with <paramref name="expectedVersion"/>, that the row changed since it was read: 409).
    /// </summary>
    public SqlCommandSpec BuildDelete(EntityDescriptor entity, Guid id, EntityPermissions permissions, CriteriaContext context,
        long? expectedVersion = null)
    {
        var key = MutableKey(entity);
        if (!permissions.CanDelete)
            throw KeelForbiddenException.For(I18n.MessageCodes.ForbiddenDelete, entity);
        var b = Begin(entity, permissions, context);
        var tenant = b.Param(TypedValue.Guid(context.TenantId), null);
        var idParam = b.Param(TypedValue.Guid(id), key);
        var guard = Guard(b, permissions.DeletePredicate, permissions.ReadPredicate);
        if (expectedVersion is { } version) guard.Add(RowVersion("t") + " = " + b.Param(TypedValue.Int64(version), null));
        var (alias, where) = MutationWhere(b, key, tenant, idParam, guard);
        var sql = "DELETE FROM " + Dialect.Table(entity) + " AS " + alias + " WHERE " + where;
        return new SqlCommandSpec { Sql = sql, Parameters = b.Parameters, Columns = [] };
    }

    private MemberDescriptor MutableKey(EntityDescriptor entity)
    {
        if (!Dialect.SupportsMutations)
            throw new NotSupportedException($"{Dialect.Name} does not support row updates or deletes.");
        return entity.Key ?? throw new NotSupportedException($"'{entity.Id}' is append-only (telemetry).");
    }

    private static List<string> Guard(SqlQueryBuilder b, CriteriaNode operation, CriteriaNode read)
    {
        var guard = new List<string>();
        if (b.PermissionCriteria(operation) is { } op) guard.Add(op);
        if (b.PermissionCriteria(read) is { } r && !Equals(operation, read)) guard.Add(r);
        return guard;
    }

    /// <summary>
    /// Plain form: <c>t.tenant_id = $1 AND t.id = $2 AND guard</c>. When the guard needs reference joins, the target row is
    /// matched through <c>EXISTS (SELECT 1 FROM table AS t LEFT JOIN .. WHERE t = u AND guard)</c> with outer alias <c>u</c>.
    /// </summary>
    private (string Alias, string Where) MutationWhere(SqlQueryBuilder b, MemberDescriptor key, string tenant, string id, List<string> guard)
    {
        if (!b.HasJoins)
        {
            var parts = new List<string>
            {
                b.Column("t", SqlQueryBuilder.TenantColumn) + " = " + tenant,
                b.Column("t", key) + " = " + id,
            };
            parts.AddRange(guard);
            return ("t", string.Join(" AND ", parts));
        }
        var inner = new List<string>
        {
            b.Column("t", SqlQueryBuilder.TenantColumn) + " = " + b.Column("u", SqlQueryBuilder.TenantColumn),
            b.Column("t", key) + " = " + b.Column("u", key),
        };
        inner.AddRange(guard);
        var where = b.Column("u", SqlQueryBuilder.TenantColumn) + " = " + tenant + " AND " + b.Column("u", key) + " = " + id
            + " AND EXISTS (SELECT 1" + b.From() + " WHERE " + string.Join(" AND ", inner) + ")";
        return ("u", where);
    }

    private static List<SqlColumn> ReturnedColumns(EntityDescriptor entity, EntityPermissions permissions, MutationOptions? options) =>
        options?.ReturnAllMembers == true
            ? [.. entity.Members.Select(m => new SqlColumn(m.Name, m.DataType, SqlColumnKind.Member, m, IsInternal: !permissions.CanReadMember(m.Index)))]
            : ReadableRootColumns(entity, permissions);

    /// <summary>Readable root members; the key (internal) when nothing is readable, so RETURNING always yields the row.</summary>
    private static List<SqlColumn> ReadableRootColumns(EntityDescriptor entity, EntityPermissions permissions)
    {
        List<SqlColumn> columns =
            [.. entity.Members.Where(m => permissions.CanReadMember(m.Index)).Select(m => new SqlColumn(m.Name, m.DataType, SqlColumnKind.Member, m))];
        if (columns.Count == 0 && entity.Key is { } key)
            columns.Add(new SqlColumn(key.Name, key.DataType, SqlColumnKind.Member, key, IsInternal: true));
        return columns;
    }

    private static void CheckShape(EntityDescriptor entity, IReadOnlyList<TypedValue> values, IReadOnlyList<bool> present)
    {
        if (values.Count != entity.Members.Count || present.Count != entity.Members.Count)
            throw new ArgumentException($"Expected {entity.Members.Count} values for '{entity.Id}'.");
    }

    private static TypedValue CheckValue(MemberDescriptor m, TypedValue v)
    {
        if (v.Type != m.DataType)
            throw new ArgumentException($"Value of '{m.Id}' is {v.Type}, expected {m.DataType}.");
        if (v.IsNull && !m.IsNullable)
            throw new KeelQueryException($"Field '{m.Name}' cannot be null.");
        return v;
    }
}

/// <summary>Options of a session mutation (<see cref="SqlCompiler.BuildInsert(EntityDescriptor, IReadOnlyList{TypedValue}, IReadOnlyList{bool}, EntityPermissions, CriteriaContext, MutationOptions?)"/>).</summary>
public sealed class MutationOptions
{
    /// <summary>Per member index: the value was set by trusted server logic (EntityLogic OnCreated/OnSaving), so the member
    /// write/create permission is not required. Type/object permissions, the scope re-check and reference checks still apply.</summary>
    public IReadOnlyList<bool>? Trusted { get; init; }

    /// <summary>RETURNING every member (unreadable ones internal), so the session can refresh the object with stored values.</summary>
    public bool ReturnAllMembers { get; init; }

    /// <summary>UPDATE only: the row version (<see cref="SqlCompiler.VersionColumn"/>) the row must still have; zero rows then means
    /// a concurrent change (409) rather than 404.</summary>
    public long? ExpectedVersion { get; init; }

    public bool IsTrusted(int member) => Trusted is { } t && (uint)member < (uint)t.Count && t[member];
}
