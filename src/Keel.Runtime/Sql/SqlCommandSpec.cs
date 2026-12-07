using Keel.Metadata;
using Keel.Runtime.Query;

namespace Keel.Runtime.Sql;

/// <summary>A typed parameter. <see cref="Name"/> is <c>p1</c>, <c>p2</c>, ... in placeholder order of creation.</summary>
public sealed record SqlParameterSpec(string Name, int Ordinal, DataType DataType, TypedValue Value);

/// <summary>What a projected column holds.</summary>
public enum SqlColumnKind : byte
{
    /// <summary>A root member value (<see cref="SqlColumn.Name"/> = member name).</summary>
    Member,
    /// <summary>A one-hop reference value (<see cref="SqlColumn.Name"/> = "Ref.Member"), NULL when the target is unreadable.</summary>
    Reference,
    /// <summary>The group key of a grouped query.</summary>
    GroupKey,
    /// <summary>Row count of a group (<see cref="SqlColumn.Name"/> = "count").</summary>
    Count,
    /// <summary>Aggregate value (<see cref="SqlColumn.Name"/> = "Sum(Price)").</summary>
    Aggregate,
    /// <summary>A computed per-object permission flag (Boolean), e.g. <c>$canWrite</c> of a get-by-key.</summary>
    Capability,
    /// <summary>The row version (Int64, PostgreSQL <c>xmin</c>) used for optimistic concurrency (<see cref="SqlCompiler.VersionColumn"/>).</summary>
    Version,
    /// <summary>Number of readable elements of a collection (Int64, <see cref="SqlColumn.Name"/> = collection name).</summary>
    CollectionCount,
}

/// <summary>
/// A projected column, in SELECT order. <see cref="IsInternal"/> columns (keyset keys not requested by the client)
/// are read for paging but must not be returned to the client.
/// </summary>
public sealed record SqlColumn(string Name, DataType DataType, SqlColumnKind Kind, MemberDescriptor? Member, bool IsInternal = false);

/// <summary>
/// A compiled, parameterized statement. Values are never inlined into <see cref="Sql"/>.
/// For paged row queries <see cref="Page"/> describes the keyset: read up to <see cref="Limit"/> rows (= Take + 1); if more than
/// <see cref="KeysetPage.Take"/> rows arrive, drop the extra row and return <see cref="KeysetPage.CreateCursor"/> of the last kept row.
/// </summary>
public sealed class SqlCommandSpec
{
    public required string Sql { get; init; }
    public required IReadOnlyList<SqlParameterSpec> Parameters { get; init; }
    public required IReadOnlyList<SqlColumn> Columns { get; init; }
    /// <summary>LIMIT applied in SQL (Take + 1 for paged rows, MaxGroups + 1 for groups); null when unlimited.</summary>
    public int? Limit { get; init; }
    public KeysetPage? Page { get; init; }

    /// <summary>
    /// Mutations only: a <c>SELECT</c> returning one boolean that must be TRUE, run in the same transaction before the statement
    /// (same tenant setting, parameter <c>p1</c> = tenant). It checks that every reference supplied in the body points to an object
    /// the caller may read; FALSE ⇒ <see cref="KeelQueryException.MissingReference"/>, the same 400 as a missing reference.
    /// Null when nothing needs checking (no references supplied, or the targets are readable without object criteria).
    /// </summary>
    public SqlCommandSpec? ReferenceCheck { get; init; }

    /// <summary>
    /// Mutations only: permission predicates (system mode, variables unresolved) the stored row must satisfy, evaluated by the
    /// executor on the RETURNING row (<see cref="Columns"/> include every root member they use, internal when unreadable).
    /// Violation ⇒ rollback + 403. Empty when the caller's scope is not object-restricted.
    /// </summary>
    public IReadOnlyList<Keel.Criteria.CriteriaNode> ScopeChecks { get; init; } = [];

    /// <summary>
    /// Row queries only: write the readable calculated members of <see cref="Security.EntityPermissions.Entity"/> after the columns of
    /// each row (every member is selected, internal when not requested). Null: no calculated members.
    /// </summary>
    public Security.EntityPermissions? Calculated { get; init; }

    public override string ToString() => Sql;
}
