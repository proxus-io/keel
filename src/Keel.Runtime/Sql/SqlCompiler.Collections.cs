using System.Text;
using Keel.Criteria;
using Keel.Metadata;
using Keel.Runtime.Query;
using Keel.Runtime.Security;

namespace Keel.Runtime.Sql;

/// <summary>Restricts a row / group query of an element entity to the elements of one owner object's collection.</summary>
/// <param name="Collection">The owner's collection (its element entity is the queried entity).</param>
/// <param name="OwnerId">Key of the owner object (the caller must be able to read it: see <see cref="SqlCompiler.BuildReadableCheck"/>).</param>
public sealed record CollectionScope(CollectionDescriptor Collection, Guid OwnerId)
{
    /// <summary>Keyset cursor binding scope: a cursor of one owner's collection is rejected for another owner or collection.</summary>
    public string Binding => Collection.Id + "/" + OwnerId.ToString("D");
}

public sealed partial class SqlCompiler
{
    /// <summary>Name of the row version column (<see cref="SqlColumnKind.Version"/>) of get-by-key, session loads and RETURNING.</summary>
    public const string VersionColumn = "$version";

    /// <summary>PostgreSQL row version: the inserting/updating transaction id <c>xmin</c> as bigint (changes on every update).</summary>
    private static string RowVersion(string? alias) => "(" + (alias is null ? "" : alias + ".") + "xmin::text)::bigint";

    private static SqlColumn VersionSqlColumn() => new(VersionColumn, DataType.Int64, SqlColumnKind.Version, null, IsInternal: true);

    /// <summary>
    /// <c>SELECT EXISTS (SELECT 1 FROM owner WHERE tenant AND key = $id AND read)</c>: whether the caller can read the object (the
    /// owner of a collection query / link). FALSE is reported as 404 (missing and unreadable are indistinguishable).
    /// </summary>
    public SqlCommandSpec BuildReadableCheck(EntityDescriptor entity, Guid id, EntityPermissions permissions, CriteriaContext context)
    {
        var key = entity.Key ?? throw new KeelQueryException($"'{entity.Caption}' has no key.");
        if (!permissions.CanRead) throw new KeelNotFoundException();
        var b = Begin(entity, permissions, context);
        var where = new List<string>
        {
            b.TenantPredicate(),
            b.Column(SqlQueryBuilder.RootAlias, key) + " = " + b.Param(TypedValue.Guid(id), key),
        };
        if (b.PermissionCriteria(permissions.ReadPredicate) is { } read) where.Add(read);
        return new SqlCommandSpec
        {
            Sql = "SELECT EXISTS (SELECT 1" + b.From() + " WHERE " + string.Join(" AND ", where) + ")",
            Parameters = b.Parameters, Limit = 1,
            Columns = [new SqlColumn("exists", DataType.Boolean, SqlColumnKind.Member, null)],
        };
    }

    /// <summary>
    /// The collection <paramref name="name"/> of <paramref name="owner"/> and its element entity, for a caller who can read the collection
    /// (<see cref="EffectivePermissions.CanReadCollection"/>); unknown and unreadable collections fail alike (404 at the API).
    /// </summary>
    public (CollectionDescriptor Collection, EntityDescriptor Element) ResolveCollection(EntityDescriptor owner, string name,
        EffectivePermissions permissions)
    {
        var collection = owner.FindCollection(name) ?? throw new KeelNotFoundException();
        var element = Registry.Get(collection.ElementEntityId);
        if (!permissions.CanReadCollection(collection)) throw new KeelNotFoundException();
        return (collection, element);
    }

    /// <summary>
    /// Link rows of a many-to-many collection (owner side): <c>INSERT .. SELECT</c> of the readable targets among
    /// <paramref name="targetIds"/> (tenant, target read predicate), <c>ON CONFLICT DO NOTHING</c>, <c>RETURNING</c> the targets actually linked.
    /// The caller compares the targets found (<see cref="BuildReadableKeys"/>) with the requested ids first.
    /// </summary>
    public SqlCommandSpec BuildLink(CollectionDescriptor collection, Guid ownerId, IReadOnlyList<Guid> targetIds, CriteriaContext context)
    {
        var link = collection.Link ?? throw new KeelQueryException($"'{collection.Name}' is not a many-to-many collection.");
        if (!Dialect.SupportsMutations) throw new NotSupportedException($"{Dialect.Name} does not support links.");
        var element = Registry.Get(collection.ElementEntityId);
        var b = new SqlQueryBuilder(Dialect, Resolver, element, SystemPermissions.For(Registry).For(element), context);
        var tenant = b.Param(TypedValue.Guid(context.TenantId), null);
        var owner = b.Param(TypedValue.Guid(ownerId), null);
        var ids = string.Join(", ", targetIds.Select(id => b.Param(TypedValue.Guid(id), null)));
        var sql = "INSERT INTO " + b.LinkTable(link) + " (" + Dialect.Quote(SqlQueryBuilder.TenantColumn) + ", " + Dialect.Quote(link.OwnerColumn)
            + ", " + Dialect.Quote(link.TargetColumn) + ") SELECT DISTINCT " + tenant + ", " + owner + ", x FROM unnest(ARRAY[" + ids + "]::uuid[]) AS x"
            + " ON CONFLICT DO NOTHING RETURNING " + Dialect.Quote(link.TargetColumn);
        return new SqlCommandSpec { Sql = sql, Parameters = b.Parameters, Columns = [new SqlColumn("target", DataType.Guid, SqlColumnKind.Member, null)] };
    }

    /// <summary><c>DELETE FROM link WHERE tenant AND owner = $o AND target IN (..) RETURNING target</c> (targets already checked readable).</summary>
    public SqlCommandSpec BuildUnlink(CollectionDescriptor collection, Guid ownerId, IReadOnlyList<Guid> targetIds, CriteriaContext context)
    {
        var link = collection.Link ?? throw new KeelQueryException($"'{collection.Name}' is not a many-to-many collection.");
        if (!Dialect.SupportsMutations) throw new NotSupportedException($"{Dialect.Name} does not support links.");
        var element = Registry.Get(collection.ElementEntityId);
        var b = new SqlQueryBuilder(Dialect, Resolver, element, SystemPermissions.For(Registry).For(element), context);
        var sql = new StringBuilder("DELETE FROM ").Append(b.LinkTable(link)).Append(" AS l WHERE ")
            .Append(b.Column("l", SqlQueryBuilder.TenantColumn)).Append(" = ").Append(b.Param(TypedValue.Guid(context.TenantId), null))
            .Append(" AND ").Append(b.Column("l", link.OwnerColumn)).Append(" = ").Append(b.Param(TypedValue.Guid(ownerId), null))
            .Append(" AND ").Append(b.Column("l", link.TargetColumn)).Append(" IN (")
            .AppendJoin(", ", targetIds.Select(id => b.Param(TypedValue.Guid(id), null))).Append(") RETURNING ")
            .Append(b.Column("l", link.TargetColumn));
        return new SqlCommandSpec { Sql = sql.ToString(), Parameters = b.Parameters, Columns = [new SqlColumn("target", DataType.Guid, SqlColumnKind.Member, null)] };
    }

    /// <summary>
    /// <c>SELECT key FROM entity WHERE tenant AND key IN (..) AND read</c>: which of <paramref name="ids"/> exist and are readable by
    /// the caller (missing, foreign-tenant and unreadable ids are all simply absent).
    /// </summary>
    public SqlCommandSpec BuildReadableKeys(EntityDescriptor entity, IReadOnlyList<Guid> ids, EntityPermissions permissions, CriteriaContext context)
    {
        var key = entity.Key ?? throw new KeelQueryException($"'{entity.Caption}' has no key.");
        var b = Begin(entity, permissions, context);
        var where = new List<string> { b.TenantPredicate() };
        where.Add(ids.Count == 0 || !permissions.CanRead ? Dialect.Literal(false)
            : b.Column(SqlQueryBuilder.RootAlias, key) + " IN (" + string.Join(", ", ids.Select(id => b.Param(TypedValue.Guid(id), key))) + ")");
        if (b.PermissionCriteria(permissions.ReadPredicate) is { } read) where.Add(read);
        var sql = "SELECT " + b.Column(SqlQueryBuilder.RootAlias, key) + b.From() + " WHERE " + string.Join(" AND ", where)
            + Dialect.SelectSuffix(b.HasJoins);
        return new SqlCommandSpec
        {
            Sql = sql, Parameters = b.Parameters, Limit = ids.Count,
            Columns = [new SqlColumn(key.Name, key.DataType, SqlColumnKind.Member, key)],
        };
    }

    /// <summary>
    /// Keys of the objects referencing <paramref name="ownerId"/> through <paramref name="reference"/> (tenant-wide, system mode,
    /// locked <c>FOR UPDATE</c>): the dependents a delete must cascade to / set null / be restricted by. Callers check each against
    /// the caller's permissions; nothing about unreadable dependents is ever returned to a client.
    /// </summary>
    public SqlCommandSpec BuildDependents(EntityDescriptor entity, MemberDescriptor reference, Guid ownerId, CriteriaContext context)
    {
        var key = entity.Key ?? throw new KeelQueryException($"'{entity.Caption}' has no key.");
        var b = new SqlQueryBuilder(Dialect, Resolver, entity, SystemPermissions.For(Registry).For(entity), context);
        var where = b.TenantPredicate() + " AND " + b.Column(SqlQueryBuilder.RootAlias, reference) + " = " + b.Param(TypedValue.Guid(ownerId), reference);
        var sql = "SELECT " + b.Column(SqlQueryBuilder.RootAlias, key) + b.From() + " WHERE " + where + " ORDER BY "
            + b.Column(SqlQueryBuilder.RootAlias, key) + " FOR UPDATE OF " + SqlQueryBuilder.RootAlias;
        return new SqlCommandSpec
        {
            Sql = sql, Parameters = b.Parameters,
            Columns = [new SqlColumn(key.Name, key.DataType, SqlColumnKind.Member, key)],
        };
    }
}
