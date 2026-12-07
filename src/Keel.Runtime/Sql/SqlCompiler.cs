using System.Text;
using Keel.Metadata;
using Keel.Query;
using Keel.Runtime.Query;
using Keel.Runtime.Security;

namespace Keel.Runtime.Sql;

/// <summary>
/// Compiles queries and mutations to parameterized SQL for one dialect. Every statement carries
/// <c>tenant_id = @tenant</c> AND the caller's permission predicate (before filtering, grouping, aggregation and paging).
/// All client field references are validated through <see cref="FieldResolver"/> against the caller's readable members;
/// unknown and unreadable fields fail with the same message. Values are always parameters, identifiers always quoted.
/// </summary>
public sealed partial class SqlCompiler
{
    public SqlCompiler(ModelRegistry registry, ISqlDialect dialect, SqlCompilerOptions? options = null)
    {
        Registry = registry;
        Dialect = dialect;
        Options = options ?? new SqlCompilerOptions();
        Resolver = new FieldResolver(registry);
        Cursors = new KeysetCursorCodec(Options.CursorKey);
    }

    public ModelRegistry Registry { get; }
    public ISqlDialect Dialect { get; }
    public SqlCompilerOptions Options { get; }
    public FieldResolver Resolver { get; }
    public KeysetCursorCodec Cursors { get; }

    private SqlQueryBuilder Begin(EntityDescriptor entity, EntityPermissions permissions, CriteriaContext context)
    {
        if (!ReferenceEquals(permissions.Entity, entity))
            throw new ArgumentException($"Permissions are for '{permissions.Entity.Id}', not '{entity.Id}'.", nameof(permissions));
        return new SqlQueryBuilder(Dialect, Resolver, entity, permissions, context);
    }

    private static void RequireRead(EntityPermissions permissions)
    {
        if (!permissions.CanRead)
            throw KeelForbiddenException.For(I18n.MessageCodes.ForbiddenRead, permissions.Entity);
    }

    // ----------------------------------------------------------------- rows

    /// <summary>
    /// Paged rows (keyset) of a list/grid query; with <paramref name="scope"/> only the elements of one owner's collection (the
    /// cursor is bound to that owner and collection). Rows of an aggregated collection (default projection) also carry the readable
    /// calculated members (<see cref="SqlCommandSpec.Calculated"/>).
    /// </summary>
    public SqlCommandSpec BuildRows(EntityDescriptor entity, QueryRequest request, EntityPermissions permissions, CriteriaContext context,
        CollectionScope? scope = null)
    {
        if (request.GroupBy is not null || request.Aggregates.Count > 0)
            throw new KeelQueryException("Grouped queries must be compiled with BuildGroups.");
        RequireRead(permissions);
        var b = Begin(entity, permissions, context);
        var where = new List<string> { b.TenantPredicate() };
        if (scope is not null) where.Add(ScopePredicate(b, entity, scope));

        var columns = request.Select is null ? DefaultProjection(b) : ExplicitProjection(b, request.Select);
        var calculated = scope is { Collection.IsAggregated: true } && request.Select is null && entity.Calculated.Any(permissions.CanReadCalculated);
        if (calculated)
        {
            foreach (var m in entity.Members)
                if (!columns.Exists(c => c.Kind == SqlColumnKind.Member && ReferenceEquals(c.Member, m)))
                    columns.Add(new SqlColumn(m.Name, m.DataType, SqlColumnKind.Member, m, IsInternal: true));
        }
        if (b.PermissionCriteria(permissions.ReadPredicate) is { } read) where.Add(read);
        if (entity.Kind == EntityKind.Telemetry) where.Add(TimeRange(b, request, Options.MaxTelemetryRowRange));
        var filter = TreeLevelFilter(entity, request);
        if (filter is not null) where.Add(b.UserCriteria(filter));

        // Effective sort: client sort (validated) + key tiebreaker; telemetry defaults to its ORDER BY key (ties: see below).
        var keys = new List<(ResolvedField Field, bool Desc)>();
        foreach (var s in request.Sort)
        {
            var f = Resolver.Resolve(entity, s.Field, permissions, FieldUsage.Sort);
            if (!keys.Exists(k => k.Field.Path == f.Path)) keys.Add((f, s.Descending));
        }
        if (entity.Key is { } key)
        {
            if (!keys.Exists(k => !k.Field.IsReference && k.Field.Root.IsKey))
                keys.Add((new ResolvedField(key.Name, entity, key), false));
        }
        else
        {
            // Telemetry has no unique key: the readable ORDER BY key members act as keyset tiebreakers (full ties: see the OFFSET).
            foreach (var i in entity.OrderBy)
            {
                var m = entity.Members[i];
                if (permissions.CanReadMember(i) && !keys.Exists(k => !k.Field.IsReference && ReferenceEquals(k.Field.Root, m)))
                    keys.Add((new ResolvedField(m.Name, entity, m), false));
            }
        }

        var cursorColumns = new List<int>(keys.Count);
        foreach (var (f, _) in keys)
        {
            var index = columns.FindIndex(c => c.Name == f.Path);
            if (index < 0)
            {
                columns.Add(ColumnFor(f, isInternal: true));
                index = columns.Count - 1;
            }
            cursorColumns.Add(index);
        }

        var sortSpecs = keys.Select(k => new SortSpec(k.Field.Path, k.Desc)).ToArray();
        var binding = KeysetCursorCodec.Binding(entity, filter, sortSpecs, context.TenantId, CursorScope(scope?.Binding, context));
        var countsTies = entity.Key is null;
        TypedValue[]? afterValues = null;
        var afterTies = 0;
        if (request.After is { } after)
        {
            var expected = keys.Select(k => (k.Field.DataType, k.Field.IsNullable)).ToArray();
            afterValues = countsTies ? Cursors.Decode(after, binding, expected, out afterTies) : Cursors.Decode(after, binding, expected);
            where.Add(Keyset(b, keys, afterValues, inclusive: countsTies));
        }

        var take = Math.Clamp(request.Take, 1, SqlCompilerOptions.MaxTake);
        var sql = new StringBuilder("SELECT ").Append(SelectList(b, columns, keys));
        if (request.Tree is not null) AppendHasChildren(b, sql, columns);
        sql.Append(b.From()).Append(" WHERE ").AppendJoin(" AND ", where).Append(" ORDER BY ");
        for (var i = 0; i < keys.Count; i++)
        {
            if (i > 0) sql.Append(", ");
            sql.Append(OrderItem(b.SortExpression(keys[i].Field), keys[i].Desc, keys[i].Field.IsNullable));
        }
        if (countsTies)
        {
            // Without a unique key, rows may tie on every keyset key. The remaining readable members make the order of a tie group
            // deterministic (rows still equal are indistinguishable to the caller), so OFFSET can skip exactly the tie rows that
            // earlier pages returned: the inclusive keyset re-admits the cursor's tie group, and it sorts first.
            foreach (var m in entity.Members)
            {
                if (!permissions.CanReadMember(m.Index) || keys.Exists(k => !k.Field.IsReference && ReferenceEquals(k.Field.Root, m))) continue;
                sql.Append(", ").Append(OrderItem(b.Column(SqlQueryBuilder.RootAlias, m), false, m.IsNullable));
            }
        }
        sql.Append(" LIMIT ").Append(take + 1);
        if (afterTies > 0) sql.Append(" OFFSET ").Append(afterTies);
        sql.Append(Dialect.SelectSuffix(b.HasJoins));

        return new SqlCommandSpec
        {
            Sql = sql.ToString(),
            Parameters = b.Parameters,
            Columns = columns,
            Limit = take + 1,
            Page = new KeysetPage(Cursors, binding, take, cursorColumns, columns, countsTies, afterValues, afterTies),
            Calculated = calculated ? permissions : null,
        };
    }

    private static string ScopePredicate(SqlQueryBuilder b, EntityDescriptor entity, CollectionScope scope)
    {
        if (scope.Collection.ElementEntityId != entity.Id)
            throw new ArgumentException($"'{scope.Collection.Id}' is a collection of '{scope.Collection.ElementEntityId}', not '{entity.Id}'.", nameof(scope));
        return b.OwnerScope(scope.Collection, scope.OwnerId);
    }

    /// <summary>Per-object capability columns of <see cref="BuildGetById"/>: whether the caller may update / delete the object.</summary>
    public const string CanWriteColumn = "$canWrite", CanDeleteColumn = "$canDelete";

    /// <summary>
    /// One object by key with the default projection; zero rows means 404 (missing or not readable). Two computed boolean columns
    /// follow the members: <see cref="CanWriteColumn"/> and <see cref="CanDeleteColumn"/> evaluate the caller's write and delete
    /// predicates on this object (the same predicates, with the same reference joins, that guard UPDATE and DELETE), so a UI can
    /// render objects outside the caller's object-level write scope read-only instead of failing on Save with 404.
    /// </summary>
    public SqlCommandSpec BuildGetById(EntityDescriptor entity, Guid id, EntityPermissions permissions, CriteriaContext context) =>
        BuildGetById(entity, id, permissions, context, allMembers: false, []);

    /// <summary>
    /// <see cref="BuildGetById(EntityDescriptor, Guid, EntityPermissions, CriteriaContext)"/> for a detail view: additionally every
    /// member not in the default projection (internal: needed to compute calculated members, never returned) and one boolean
    /// <see cref="SqlColumnKind.Capability"/> column <c>$flag{i}</c> per <paramref name="flags"/> criteria (trusted, system mode; e.g.
    /// action TargetCriteria), after <see cref="CanWriteColumn"/>/<see cref="CanDeleteColumn"/>.
    /// </summary>
    public SqlCommandSpec BuildGetForView(EntityDescriptor entity, Guid id, EntityPermissions permissions, CriteriaContext context,
        IReadOnlyList<Keel.Criteria.CriteriaNode> flags) =>
        BuildGetById(entity, id, permissions, context, allMembers: true, flags);

    private SqlCommandSpec BuildGetById(EntityDescriptor entity, Guid id, EntityPermissions permissions, CriteriaContext context,
        bool allMembers, IReadOnlyList<Keel.Criteria.CriteriaNode> flags)
    {
        var key = entity.Key ?? throw new KeelQueryException($"'{entity.Caption}' has no key.");
        RequireRead(permissions);
        var b = Begin(entity, permissions, context);
        var where = new List<string> { b.TenantPredicate() };
        where.Add(b.Column(SqlQueryBuilder.RootAlias, key) + " = " + b.Param(TypedValue.Guid(id), key));
        var columns = DefaultProjection(b);
        if (allMembers)
        {
            foreach (var m in entity.Members)
                if (!columns.Exists(c => c.Kind == SqlColumnKind.Member && ReferenceEquals(c.Member, m)))
                    columns.Add(new SqlColumn(m.Name, m.DataType, SqlColumnKind.Member, m, IsInternal: true));
        }
        if (b.PermissionCriteria(permissions.ReadPredicate) is { } read) where.Add(read);
        var select = new StringBuilder(SelectList(b, columns, null));
        foreach (var (name, allowed, predicate) in new[]
                 {
                     (CanWriteColumn, permissions.CanWrite && Dialect.SupportsMutations, permissions.WritePredicate),
                     (CanDeleteColumn, permissions.CanDelete && Dialect.SupportsMutations, permissions.DeletePredicate),
                 })
        {
            var expression = !allowed ? Dialect.Literal(false)
                : b.PermissionCriteria(predicate) is { } guard ? "COALESCE((" + guard + "), " + Dialect.Literal(false) + ")"
                : Dialect.Literal(true);
            select.Append(", ").Append(expression);
            columns.Add(new SqlColumn(name, DataType.Boolean, SqlColumnKind.Capability, null));
        }
        for (var i = 0; i < flags.Count; i++)
        {
            select.Append(", ").Append(FlagExpression(b, flags[i]));
            columns.Add(new SqlColumn(FlagColumn(i), DataType.Boolean, SqlColumnKind.Capability, null, IsInternal: true));
        }
        if (Dialect.SupportsMutations)
        {
            select.Append(", ").Append(RowVersion(SqlQueryBuilder.RootAlias));
            columns.Add(VersionSqlColumn());
        }
        if (allMembers)
        {
            // $counts: readable elements of every readable collection (child read predicate + tenant; CanReadCollection).
            foreach (var collection in entity.Collections)
            {
                var element = Registry.Get(collection.ElementEntityId);
                if (!permissions.Owner.CanReadCollection(collection)) continue;
                select.Append(", ").Append(b.CollectionCount(collection, element));
                columns.Add(new SqlColumn(collection.Name, DataType.Int64, SqlColumnKind.CollectionCount, null, IsInternal: true));
            }
        }
        var sql = new StringBuilder("SELECT ").Append(select).Append(b.From())
            .Append(" WHERE ").AppendJoin(" AND ", where).Append(Dialect.SelectSuffix(b.HasJoins));
        return new SqlCommandSpec { Sql = sql.ToString(), Parameters = b.Parameters, Columns = columns, Limit = 1 };
    }

    /// <summary>Lookup list: key + display member, optional case-insensitive substring search on the display member.</summary>
    /// <remarks><paramref name="excludeSubtree"/> (tree entities): leave out that node and its descendants (parent pickers).</remarks>
    public SqlCommandSpec BuildLookup(EntityDescriptor entity, string? search, int take, EntityPermissions permissions, CriteriaContext context,
        Guid? excludeSubtree = null)
    {
        var key = entity.Key ?? throw new KeelQueryException($"'{entity.Caption}' does not support lookups.");
        RequireRead(permissions);
        if (search is { Length: > SqlCompilerOptions.MaxLookupSearchLength })
            throw new KeelQueryException($"Search text exceeds {SqlCompilerOptions.MaxLookupSearchLength} characters.");
        if (search is not null && !Text.KeelText.IsStorable(search))
            throw new KeelQueryException(Text.KeelText.NotStorableMessage);
        var b = Begin(entity, permissions, context);
        var where = new List<string> { b.TenantPredicate() };
        if (b.PermissionCriteria(permissions.ReadPredicate) is { } read) where.Add(read);
        if (excludeSubtree is { } excluded) where.Add(b.UserCriteria(ExcludeSubtree(entity, excluded)));

        var display = permissions.CanReadMember(entity.DisplayIndex) ? entity.Display : key;
        var columns = new List<SqlColumn> { new(key.Name, key.DataType, SqlColumnKind.Member, key) };
        if (!display.IsKey) columns.Add(new(display.Name, display.DataType, SqlColumnKind.Member, display));
        var displayExpr = b.Column(SqlQueryBuilder.RootAlias, display);
        if (!string.IsNullOrEmpty(search))
        {
            var target = display.DataType == DataType.String ? displayExpr : Dialect.CastToText(displayExpr);
            where.Add(Dialect.ILike(target, b.Param(TypedValue.String("%" + SqlText.EscapeLike(search) + "%"), null)));
        }

        take = Math.Clamp(take, 1, SqlCompilerOptions.MaxLookupTake);
        var sql = new StringBuilder("SELECT ").AppendJoin(", ", columns.Select(c => b.Column(SqlQueryBuilder.RootAlias, c.Member!)))
            .Append(b.From()).Append(" WHERE ").AppendJoin(" AND ", where).Append(" ORDER BY ");
        if (!display.IsKey) sql.Append(OrderItem(b.SortExpression(displayExpr, display.DataType), false, display.IsNullable)).Append(", ");
        sql.Append(OrderItem(b.Column(SqlQueryBuilder.RootAlias, key), false, false)).Append(" LIMIT ").Append(take);
        return new SqlCommandSpec { Sql = sql.ToString(), Parameters = b.Parameters, Columns = columns, Limit = take };
    }

    // ----------------------------------------------------------------- shared helpers

    /// <summary>All readable, non-hidden members (+ key) and, after each readable reference, its readable display path.</summary>
    private List<SqlColumn> DefaultProjection(SqlQueryBuilder b)
    {
        var entity = b.Root;
        var permissions = b.Permissions;
        var columns = new List<SqlColumn>();
        foreach (var m in entity.Members)
        {
            // A hidden [Currency] code member still comes along with a shown money member: the client formats the amount with it.
            if (!permissions.CanReadMember(m.Index) || (m.Hidden && !m.IsKey && !IsShownCurrency(entity, m))) continue;
            columns.Add(new SqlColumn(m.Name, m.DataType, SqlColumnKind.Member, m));
            if (m.ReferenceEntityId is null) continue;
            var target = Registry.Get(m.ReferenceEntityId);
            var tp = permissions.Owner.For(target);
            if (!tp.CanRead || !tp.CanReadMember(target.DisplayIndex)) continue;
            var path = FieldResolver.ReferenceName(m) + "." + target.Display.Name;
            var field = new ResolvedField(path, entity, m, target, target.Display);
            b.Expression(field); // registers the join now: joins (and their parameters) follow projection order
            columns.Add(ColumnFor(field, isInternal: false));
        }
        return columns;
    }

    private static bool IsShownCurrency(EntityDescriptor entity, MemberDescriptor code) =>
        entity.Members.Any(m => m.CurrencyMember == code.Name && !m.Hidden);

    private List<SqlColumn> ExplicitProjection(SqlQueryBuilder b, IReadOnlyList<string> select)
    {
        var columns = new List<SqlColumn>();
        foreach (var path in select)
        {
            var f = Resolver.Resolve(b.Root, path, b.Permissions, FieldUsage.Select);
            if (columns.Exists(c => c.Name == f.Path)) continue;
            b.Expression(f);
            columns.Add(ColumnFor(f, isInternal: false));
        }
        return columns;
    }

    private static SqlColumn ColumnFor(ResolvedField f, bool isInternal) => f.IsReference
        ? new SqlColumn(f.Path, f.DataType, SqlColumnKind.Reference, f.TargetMember, isInternal)
        : new SqlColumn(f.Path, f.DataType, SqlColumnKind.Member, f.Root, isInternal);

    private string SelectList(SqlQueryBuilder b, List<SqlColumn> columns, List<(ResolvedField Field, bool Desc)>? keys)
    {
        var sb = new StringBuilder();
        foreach (var c in columns)
        {
            if (sb.Length > 0) sb.Append(", ");
            var f = keys?.Find(k => k.Field.Path == c.Name).Field ?? Resolver.Resolve(b.Root, c.Name, null, FieldUsage.Select);
            sb.Append(b.Expression(f));
        }
        return sb.ToString();
    }

    /// <summary>The cursor scope: the collection binding and the sort collation, so a cursor of one collation is rejected under another
    /// (its position would be meaningless in the other order).</summary>
    private static string? CursorScope(string? scope, CriteriaContext context) =>
        context.SortCollation is { } c ? scope + "|collate:" + c : scope;

    private string OrderItem(string expression, bool desc, bool nullable) =>
        expression + (desc ? " DESC" : " ASC") + (nullable ? " NULLS LAST" : "");

    /// <summary>
    /// Keyset predicate "row comes after the cursor" for ORDER BY k1..kn (each ASC/DESC NULLS LAST):
    /// OR_i ( k1 ≡ c1 AND .. AND k(i-1) ≡ c(i-1) AND after(ki, ci) ), where ≡ treats NULL = NULL and
    /// after(k, NULL) is FALSE (NULLs sort last) while after(k, c) is <c>k &gt; c OR k IS NULL</c> (ASC) / <c>k &lt; c OR k IS NULL</c> (DESC).
    /// <paramref name="inclusive"/> (telemetry, no unique key) also admits rows equal on all keys; the statement then skips the ones
    /// already returned with the cursor's tie count (OFFSET), so every row is returned exactly once.
    /// Under a sort collation (<see cref="CriteriaContext.SortCollation"/>) the ordering comparison of text keys uses the same collated
    /// expression as ORDER BY, while ≡ stays the plain (code point) equality: PostgreSQL's deterministic ICU collations break ICU ties by
    /// byte order, so collated equality is byte equality and the order is total.
    /// </summary>
    private static string Keyset(SqlQueryBuilder b, IReadOnlyList<(ResolvedField Field, bool Desc)> keys, TypedValue[] values, bool inclusive)
    {
        var disjuncts = new List<string>();
        var prefix = new List<string>();
        for (var i = 0; i < keys.Count; i++)
        {
            var (f, desc) = keys[i];
            var expr = b.Expression(f);
            var value = values[i];
            if (value.IsNull)
            {
                prefix.Add(expr + " IS NULL");
                continue;
            }
            var p = b.Param(value, f.Leaf);
            var after = b.SortExpression(expr, f.DataType) + (desc ? " < " : " > ") + p;
            if (f.IsNullable) after = "(" + after + " OR " + expr + " IS NULL)";
            disjuncts.Add(prefix.Count == 0 ? after : "(" + string.Join(" AND ", prefix) + " AND " + after + ")");
            prefix.Add(expr + " = " + p);
        }
        if (inclusive) disjuncts.Add(prefix.Count == 1 ? prefix[0] : "(" + string.Join(" AND ", prefix) + ")");
        return disjuncts.Count switch
        {
            0 => b.Dialect.Literal(false),
            1 => disjuncts[0],
            _ => "(" + string.Join(" OR ", disjuncts) + ")",
        };
    }

    /// <summary>Mandatory telemetry time window: <c>time &gt;= from AND time &lt; to</c>, bounded by <paramref name="max"/>.</summary>
    private string TimeRange(SqlQueryBuilder b, QueryRequest request, TimeSpan max)
    {
        var entity = b.Root;
        if (request.From is not { } from || request.To is not { } to)
            throw new KeelQueryException("Telemetry queries require 'from' and 'to'.");
        if (to <= from)
            throw new KeelQueryException("'to' must be later than 'from'.");
        if (to - from > max)
            throw new KeelQueryException($"The time range exceeds the maximum of {max.TotalDays:0.##} days.");
        var time = Resolver.Resolve(entity, entity.Members[entity.TimeIndex].Name, b.Permissions, FieldUsage.Select);
        var expr = b.Expression(time);
        return expr + " >= " + b.Param(TypedValue.DateTime(from), time.Leaf) + " AND " + expr + " < " + b.Param(TypedValue.DateTime(to), time.Leaf);
    }
}
