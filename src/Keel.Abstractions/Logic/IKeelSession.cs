using Keel.Criteria;
using Keel.Data;
using Keel.Metadata;
using Keel.Query;
using Keel.Security;

namespace Keel.Logic;

/// <summary>
/// A secured unit of work (XAF IObjectSpace + SecuredObjectSpace): one PostgreSQL transaction for one caller and tenant.
/// <list type="bullet">
/// <item>Every load applies the tenant and the caller's read predicate (system sessions: the tenant only). Loaded objects are
/// tracked (identity map per entity and key) and change-tracked by snapshot: no reflection, no proxies.</item>
/// <item><see cref="CommitAsync"/> runs entity logic (OnSaving / OnDeleting), validation (annotations, [Unique], [RuleCriteria],
/// EntityLogic.Validate) and then writes inserts, updates (changed columns only) and deletes through the same permission-checked
/// SQL as the generic API, in one transaction. Any failure rolls everything back.</item>
/// <item>Member write permissions apply to changes made by the caller (request body, action code). Changes made by entity logic
/// hooks (OnCreated defaults, OnSaving) are trusted and bypass member <i>write</i> permissions only; type/object permissions,
/// the object scope re-check and reference checks always apply.</item>
/// </list>
/// </summary>
public interface IKeelSession : IAsyncDisposable
{
    /// <summary>The caller (for system sessions a synthetic system user of the tenant).</summary>
    CurrentUser User { get; }
    /// <summary>True for sessions created with <c>KeelSession.CreateSystem</c> (no role permissions apply, the tenant does).</summary>
    bool IsSystem { get; }
    /// <summary>The session's clock value (request time), also the criteria variable <c>now</c>.</summary>
    DateTimeOffset Now { get; }

    /// <summary>A new object: key assigned, entity logic OnCreated applied. Inserted on commit.</summary>
    T Create<T>() where T : class, IKeelEntity<T>;

    /// <summary>The object with <paramref name="id"/> if it exists and is readable, else null. <paramref name="forUpdate"/> locks
    /// the row until the transaction ends (use it before read-modify-write such as stock counters).</summary>
    ValueTask<T?> GetAsync<T>(Guid id, bool forUpdate = false, CancellationToken cancellationToken = default) where T : class, IKeelEntity<T>;

    /// <summary>Readable objects matching <paramref name="filter"/> (trusted server criteria: any member may be used).
    /// <paramref name="take"/> is clamped to [1, 1000]. Already tracked objects are returned as tracked (with pending changes).</summary>
    ValueTask<IReadOnlyList<T>> QueryAsync<T>(CriteriaNode? filter = null, IReadOnlyList<SortSpec>? sort = null, int take = 100,
        CancellationToken cancellationToken = default) where T : class, IKeelEntity<T>;

    /// <summary>All readable objects matching <paramref name="filter"/>, loaded page by page (keyset on the key).</summary>
    IAsyncEnumerable<T> StreamAsync<T>(CriteriaNode? filter = null, CancellationToken cancellationToken = default) where T : class, IKeelEntity<T>;

    /// <summary>The first readable object matching <paramref name="criteria"/> (ordered by key), or null.</summary>
    ValueTask<T?> FindObjectAsync<T>(CriteriaNode criteria, CancellationToken cancellationToken = default) where T : class, IKeelEntity<T>;

    /// <summary>Marks a tracked object for deletion (a new, uncommitted object is simply dropped).</summary>
    void Delete<T>(T obj) where T : class, IKeelEntity<T>;

    bool IsNew(object obj);
    bool IsDeleted(object obj);

    /// <summary>
    /// The readable elements of <paramref name="collection"/> of <paramref name="owner"/> as this unit of work sees them: one-to-many and
    /// aggregated collections merge the stored elements (caller's read predicate) with tracked changes (new elements pointing at the
    /// owner are included, deleted ones and ones moved to another owner excluded); many-to-many returns the linked readable targets.
    /// <paramref name="filter"/> is trusted server criteria on the element entity.
    /// </summary>
    ValueTask<IReadOnlyList<TElement>> LoadCollectionAsync<TOwner, TElement>(TOwner owner, CollectionHandle<TOwner, TElement> collection,
        CriteriaNode? filter = null, CancellationToken cancellationToken = default)
        where TOwner : class, IKeelEntity<TOwner> where TElement : class, IKeelEntity<TElement>;

    /// <summary>Links readable <paramref name="targetIds"/> to <paramref name="owner"/> (many-to-many; immediately, in the session's
    /// transaction). The caller must be able to write the owner; a missing or unreadable target fails like a missing reference (400).
    /// Returns the number of new links.</summary>
    ValueTask<int> LinkAsync<TOwner, TTarget>(TOwner owner, CollectionHandle<TOwner, TTarget> collection, IEnumerable<Guid> targetIds,
        CancellationToken cancellationToken = default)
        where TOwner : class, IKeelEntity<TOwner> where TTarget : class, IKeelEntity<TTarget>;

    /// <summary>Removes links (see <see cref="LinkAsync"/>); returns the number of removed links.</summary>
    ValueTask<int> UnlinkAsync<TOwner, TTarget>(TOwner owner, CollectionHandle<TOwner, TTarget> collection, IEnumerable<Guid> targetIds,
        CancellationToken cancellationToken = default)
        where TOwner : class, IKeelEntity<TOwner> where TTarget : class, IKeelEntity<TTarget>;

    /// <summary>The row version (PostgreSQL <c>xmin</c>) <paramref name="obj"/> was loaded with; null for new objects.</summary>
    long? GetVersion(object obj);

    /// <summary>
    /// Optimistic concurrency: the object must still have <paramref name="version"/> (e.g. a client's <c>If-Match</c>). Checked now
    /// against the loaded version and again by the UPDATE/DELETE (<c>WHERE xmin = version</c>); a mismatch is a 409 conflict.
    /// </summary>
    void ExpectVersion(object obj, long version);

    /// <summary>
    /// A dry run (import preview): writes are checked and executed, then rolled back; the session is never committed, so OnSaved,
    /// audit, outbox and change events never happen. Logic with external side effects in OnSaving / Validate should skip them.
    /// </summary>
    bool IsDryRun => false;

    /// <summary>Runs logic and validation and writes all changes in one transaction. A session commits at most once.</summary>
    ValueTask CommitAsync(CancellationToken cancellationToken = default);
}
