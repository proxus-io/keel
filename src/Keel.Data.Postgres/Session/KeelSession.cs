using System.Runtime.CompilerServices;
using Keel.Criteria;
using Keel.Data;
using Keel.Logic;
using Keel.Metadata;
using Keel.Query;
using Keel.Runtime;
using Keel.Runtime.Data;
using Keel.Runtime.Query;
using Keel.Runtime.Security;
using Keel.Runtime.Sql;
using Keel.Security;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Keel.Data.Postgres;

/// <summary>
/// The PostgreSQL <see cref="IKeelSession"/>: a secured unit of work for one caller and tenant in one transaction (opened lazily
/// on the first database access, with the transaction-local tenant setting). See <see cref="IKeelSession"/> for the security rules.
/// Create one per request / action with <see cref="Open"/>; trusted background code uses <see cref="CreateSystem"/>.
/// Not thread-safe.
/// </summary>
public sealed partial class KeelSession : IKeelSession
{
    private readonly Dictionary<(string Entity, Guid Key), SessionEntry> _byKey = [];
    private readonly Dictionary<object, SessionEntry> _byObject = new(ReferenceEqualityComparer.Instance);
    private readonly List<SessionEntry> _entries = [];
    private NpgsqlConnection? _connection;
    private NpgsqlTransaction? _transaction;
    private bool _completed;
    /// <summary>True while entity logic runs inside CommitAsync: objects it loads or creates are trusted.</summary>
    private bool _inLogic;
    private int _deleteOrder;
    private readonly List<PendingAudit> _pendingAudit = [];
    private readonly List<LiveLink> _pendingLive = [];

    private KeelSession(PostgresExecutor executor, CurrentUser user, EffectivePermissions permissions, bool isSystem, DateTimeOffset now,
        IServiceProvider? services, ILogger? logger, Keel.Runtime.Time.TimeAnchor? time)
    {
        Executor = executor;
        User = user;
        Permissions = permissions;
        IsSystem = isSystem;
        Context = CriteriaContext.For(user, now) with
        {
            Time = time ?? (isSystem ? executor.SystemTime?.Invoke(user.TenantId) : executor.UserTime?.Invoke(user.TenantId, user.UserId))
                ?? Keel.Runtime.Time.TimeAnchor.Utc,
        };
        Services = services;
        Logger = logger;
    }

    /// <summary>A session for <paramref name="user"/> with its effective <paramref name="permissions"/>; <paramref name="time"/> anchors
    /// relative dates (the caller's viewer zone; default <see cref="PostgresExecutor.UserTime"/>, else UTC).</summary>
    public static KeelSession Open(PostgresExecutor executor, CurrentUser user, EffectivePermissions permissions, DateTimeOffset now,
        IServiceProvider? services = null, ILogger? logger = null, CancellationToken aborted = default, Keel.Runtime.Time.TimeAnchor? time = null)
    {
        ArgumentNullException.ThrowIfNull(executor);
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(permissions);
        return new KeelSession(executor, user, permissions, false, now, services, logger, time) { Aborted = aborted };
    }

    /// <summary>
    /// A system session for trusted server code (jobs, seeding, integrations): no role permissions apply, the tenant does. The
    /// <paramref name="reason"/> is mandatory and logged (Information, event 20) with the tenant, so every privileged unit of work
    /// is auditable. The session's user id is <see cref="Guid.Empty"/>. Relative dates are anchored in <paramref name="time"/>, else the
    /// tenant's zone (<see cref="PostgresExecutor.SystemTime"/>) with Monday weeks.
    /// </summary>
    public static KeelSession CreateSystem(PostgresExecutor executor, Guid tenantId, string reason, DateTimeOffset now,
        IServiceProvider? services = null, ILogger? logger = null, Keel.Runtime.Time.TimeAnchor? time = null)
    {
        ArgumentNullException.ThrowIfNull(executor);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (tenantId == Guid.Empty) throw new ArgumentException("A system session needs a tenant.", nameof(tenantId));
        var user = new CurrentUser(Guid.Empty, tenantId, "system", [SystemPermissions.RoleName]);
        if (logger is not null) SessionLog.SystemSession(logger, tenantId, reason);
        return new KeelSession(executor, user, SystemPermissions.For(executor.Compiler.Registry), true, now, services, logger, time)
        {
            Reason = reason,
        };
    }

    public PostgresExecutor Executor { get; }
    public CurrentUser User { get; }
    public EffectivePermissions Permissions { get; }
    public bool IsSystem { get; }
    /// <summary>Why a system session was created (null for user sessions).</summary>
    public string? Reason { get; private init; }

    /// <summary>The audit reason of a user session (the request's reason header); system sessions record <see cref="Reason"/>.</summary>
    public string? AuditReason { get; set; }

    /// <summary>How the request arrived when not through the REST API (e.g. <c>mcp</c>): stored in the audit rows' <c>channel</c>.</summary>
    public string? AuditChannel { get; set; }

    /// <summary>Texts of validation messages (the caller's locale for request sessions; English templates otherwise).</summary>
    public Keel.Runtime.I18n.TextSource Text { get; set; } = Keel.Runtime.I18n.TextSource.Invariant;

    /// <summary>Records that <paramref name="action"/> ran on <paramref name="targetId"/> (audit row <c>action</c>, written with the commit
    /// when the entity is audited; parameters are never stored).</summary>
    public void RecordAction(ActionDescriptor action, Guid targetId)
    {
        ArgumentNullException.ThrowIfNull(action);
        var entity = Registry.Get(action.EntityId);
        if (Executor.Journal.IsAudited(entity))
            _pendingAudit.Add(new PendingAudit(entity, targetId, Runtime.Audit.AuditOp.Action, Runtime.Audit.AuditDiff.Action(action.Id)));
    }

    /// <summary>Entity id of the audit rows of administrative security acts (<see cref="RecordSecurityAudit"/>).</summary>
    public const string SecurityAuditEntity = "Keel.Security";

    /// <summary>
    /// Records a privileged administrative act (e.g. starting "view as") as an <c>action</c> audit row of entity
    /// <see cref="SecurityAuditEntity"/>, written with the commit in the tenant's hash chain whatever the audit policy says.
    /// <paramref name="changes"/> is the row's JSON (<c>[{"a":"$viewAs",...}]</c>); the reason is <see cref="AuditReason"/>.
    /// </summary>
    public void RecordSecurityAudit(Guid objectId, string changes) => RecordFrameworkAudit(SecurityAuditEntity, objectId, Runtime.Audit.AuditOp.Action, changes);

    /// <summary>
    /// Records a change of framework-owned data (e.g. <c>Keel.Branding</c>) as an audit row of <paramref name="entityId"/> (a <c>Keel.*</c>
    /// id, never a model entity), written with the commit in the tenant's hash chain whatever the audit policy says.
    /// </summary>
    public void RecordFrameworkAudit(string entityId, Guid objectId, Runtime.Audit.AuditOp op, string changes)
    {
        ArgumentException.ThrowIfNullOrEmpty(changes);
        if (!entityId.StartsWith("Keel.", StringComparison.Ordinal)) throw new ArgumentException("Framework audit ids start with 'Keel.'.", nameof(entityId));
        _pendingAudit.Add(new PendingAudit(null, objectId, op, changes) { RawEntityId = entityId });
    }

    /// <summary>
    /// A read-only session ("view as"): <see cref="CommitAsync"/> fails with 403 <c>keel.viewAs.readOnly</c> when there is anything to
    /// write or audit, and links cannot be changed. Belt and braces behind the HTTP operation allowlist.
    /// </summary>
    public bool ReadOnly { get; set; }

    private void EnsureWritable()
    {
        if (ReadOnly) throw new KeelForbiddenException("Viewing as another role is read-only.") { Code = Runtime.I18n.MessageCodes.ViewAsReadOnly };
    }

    public CriteriaContext Context { get; }
    public DateTimeOffset Now => Context.NowUtc;
    public IServiceProvider? Services { get; }
    /// <summary>
    /// The request's cancellation token, handed to <c>OnCreated</c> hooks as <see cref="LogicContext.Aborted"/> (the other hooks get the
    /// token passed to <see cref="CommitAsync"/>). Default: none.
    /// </summary>
    public CancellationToken Aborted { get; private init; }
    internal ILogger? Logger { get; }
    private SqlCompiler Compiler => Executor.Compiler;
    private ModelRegistry Registry => Executor.Compiler.Registry;

    /// <summary>All tracked objects, in tracking order.</summary>
    public IReadOnlyList<SessionEntry> Entries => _entries;

    /// <summary>
    /// Validation errors of the first tracked object (the object of a create / update request) are keyed by member, so forms can show
    /// them on their fields; errors of every other object are object-level (<c>""</c>), prefixed with the object's caption and display
    /// name. False (server actions): every object's errors are object-level.
    /// </summary>
    public bool FirstObjectErrorsByMember { get; set; } = true;

    // ----------------------------------------------------------------- typed API

    public T Create<T>() where T : class, IKeelEntity<T> => (T)Create(T.Descriptor).Object;

    public async ValueTask<T?> GetAsync<T>(Guid id, bool forUpdate = false, CancellationToken cancellationToken = default)
        where T : class, IKeelEntity<T>
    {
        var entry = await LoadAsync(T.Descriptor, id, Operations.Read, forUpdate, [], cancellationToken);
        return entry is null || entry.State == SessionObjectState.Deleted ? null : (T)entry.Object;
    }

    public async ValueTask<IReadOnlyList<T>> QueryAsync<T>(CriteriaNode? filter = null, IReadOnlyList<SortSpec>? sort = null, int take = 100,
        CancellationToken cancellationToken = default) where T : class, IKeelEntity<T>
    {
        var entries = await LoadManyAsync(T.Descriptor, new SessionLoad { Filter = filter, Sort = sort ?? [], Take = take }, cancellationToken);
        return [.. entries.Where(e => e.State != SessionObjectState.Deleted).Select(e => (T)e.Object)];
    }

    public async IAsyncEnumerable<T> StreamAsync<T>(CriteriaNode? filter = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        where T : class, IKeelEntity<T>
    {
        Guid? after = null;
        while (true)
        {
            var page = await LoadManyAsync(T.Descriptor,
                new SessionLoad { Filter = filter, Take = SqlCompilerOptions.MaxTake, AfterKey = after }, cancellationToken);
            foreach (var e in page)
                if (e.State != SessionObjectState.Deleted) yield return (T)e.Object;
            if (page.Count < SqlCompilerOptions.MaxTake) yield break;
            after = page[^1].Key;
        }
    }

    public async ValueTask<T?> FindObjectAsync<T>(CriteriaNode criteria, CancellationToken cancellationToken = default) where T : class, IKeelEntity<T>
    {
        ArgumentNullException.ThrowIfNull(criteria);
        var list = await QueryAsync<T>(criteria, null, 1, cancellationToken);
        return list.Count > 0 ? list[0] : null;
    }

    public void Delete<T>(T obj) where T : class, IKeelEntity<T> => Delete(Entry(obj));

    public bool IsNew(object obj) => Entry(obj).State == SessionObjectState.New;
    public bool IsDeleted(object obj) => Entry(obj).State == SessionObjectState.Deleted;

    // ----------------------------------------------------------------- untyped API (hosts)

    /// <summary>The tracking entry of <paramref name="obj"/>; objects not created or loaded by this session are rejected.</summary>
    public SessionEntry Entry(object obj) =>
        _byObject.TryGetValue(obj, out var e) ? e : throw new InvalidOperationException("The object is not tracked by this session.");

    /// <summary>A new object of <paramref name="entity"/> (key assigned with uuidv7, OnCreated applied). 403 without Create permission.</summary>
    public SessionEntry Create(EntityDescriptor entity, Guid? key = null)
    {
        EnsureOpen();
        var permissions = Permissions.For(RequireStored(entity));
        if (!permissions.CanCreate) throw KeelForbiddenException.For(Keel.Runtime.I18n.MessageCodes.ForbiddenCreate, entity);
        var keyMember = entity.Key!;
        var id = key ?? Guid.CreateVersion7();
        if (_byKey.ContainsKey((entity.Id, id)))
            throw new KeelConflictException("An object with the same key already exists.");
        var pristine = ObjectJson.Snapshot(entity, entity.Type!.New());
        pristine[keyMember.Index] = TypedValue.Guid(id);
        // State machines: the initial state is set before OnCreated and granted (the member is not creatable for callers).
        var initial = pristine;
        TypedValue?[]? granted = null;
        foreach (var machine in Registry.StateMachinesOf(entity.Id))
        {
            if (ReferenceEquals(initial, pristine)) initial = (TypedValue[])pristine.Clone();
            granted ??= new TypedValue?[entity.Members.Count];
            var state = TypedValue.Enum(checked((int)machine.Initial));
            initial[machine.MemberIndex] = state;
            granted[machine.MemberIndex] = state;
        }
        var obj = ObjectJson.Materialize(entity, initial);
        var entry = new SessionEntry(entity, obj, id, SessionObjectState.New, pristine, _inLogic) { Pristine = pristine, Granted = granted };
        Track(entry);
        var context = new LogicContext(this, Services, Aborted);
        foreach (var logic in Registry.LogicOf(entity.Id)) logic.Created(obj, context);
        entry.Baseline = entry.Current();
        if (!entry.Baseline[keyMember.Index].Equals(TypedValue.Guid(id)))
            throw new InvalidOperationException($"OnCreated of '{entity.Id}' must not change the key.");
        return entry;
    }

    /// <summary>
    /// Grants the state change of <paramref name="transition"/> on a tracked object (hosts call it for every target before running the
    /// transition): if the state member ends the commit at the transition's target state, the change is trusted although the member is
    /// not writable for the caller. Any other final value is an ordinary caller change (403 unless the caller may set the state).
    /// </summary>
    public void AllowTransition(SessionEntry entry, TransitionDescriptor transition)
    {
        EnsureOpen();
        if (!string.Equals(entry.Entity.Id, transition.Machine.EntityId, StringComparison.Ordinal))
            throw new ArgumentException($"'{transition.Id}' does not belong to '{entry.Entity.Id}'.", nameof(transition));
        entry.Granted ??= new TypedValue?[entry.Entity.Members.Count];
        entry.Granted[transition.Machine.MemberIndex] = TypedValue.Enum(checked((int)transition.To));
        entry.GrantedTransition = transition;
    }

    /// <summary>
    /// Overlays request-body values (row value convention, by member index) onto a tracked object, replacing its instance. Supplied
    /// members are caller changes and are always written and checked (member write permission, reference read check).
    /// </summary>
    public void Apply(SessionEntry entry, IReadOnlyList<object?> values, IReadOnlyList<bool> present)
    {
        EnsureOpen();
        var entity = entry.Entity;
        var current = entry.Current();
        foreach (var m in entity.Members)
        {
            if (!present[m.Index]) continue;
            if (m.IsKey) continue;
            current[m.Index] = TypedValue.FromObject(m.DataType, values[m.Index]);
            entry.Forced[m.Index] = true;
        }
        _byObject.Remove(entry.Object);
        entry.Object = ObjectJson.Materialize(entity, current);
        _byObject[entry.Object] = entry;
    }

    /// <summary>
    /// Loads one object readable by the caller that also satisfies the <paramref name="operation"/> predicate (Read, Write or Delete).
    /// Null when missing, unreadable or outside that predicate — callers report 404 for all three. Already tracked objects are
    /// returned as tracked; a Write/Delete request for a tracked object re-checks its loaded capability.
    /// </summary>
    public async ValueTask<SessionEntry?> LoadAsync(EntityDescriptor entity, Guid id, Operations operation, bool forUpdate,
        IReadOnlyList<CriteriaNode> flags, CancellationToken cancellationToken)
    {
        if (_byKey.TryGetValue((entity.Id, id), out var tracked))
            return operation switch { Operations.Write when !tracked.CanWrite => null, Operations.Delete when !tracked.CanDelete => null, _ => tracked };
        var list = await LoadManyAsync(entity,
            new SessionLoad { Id = id, Take = 1, Operation = operation, Lock = forUpdate, Flags = flags }, cancellationToken);
        return list.Count == 0 ? null : list[0];
    }

    /// <summary>Loads objects (see <see cref="SessionLoad"/>); rows of already tracked objects return the tracked entry.</summary>
    public async ValueTask<IReadOnlyList<SessionEntry>> LoadManyAsync(EntityDescriptor entity, SessionLoad load, CancellationToken cancellationToken)
    {
        EnsureOpen();
        var permissions = Permissions.For(RequireStored(entity));
        if (!permissions.CanRead) return [];
        var spec = Compiler.BuildSessionLoad(entity, load, permissions, Context);
        var (connection, transaction) = await BeginAsync(cancellationToken);
        var rows = await PostgresExecutor.ReadAllAsync(connection, transaction, spec, cancellationToken);
        var result = new List<SessionEntry>(rows.Count);
        var n = entity.Members.Count;
        foreach (var row in rows)
        {
            var key = row[entity.KeyIndex].AsGuid;
            if (!_byKey.TryGetValue((entity.Id, key), out var entry))
            {
                var values = row[..n];
                entry = new SessionEntry(entity, ObjectJson.Materialize(entity, values), key, SessionObjectState.Loaded, values, _inLogic)
                {
                    CanWrite = row[n].AsBoolean,
                    CanDelete = row[n + 1].AsBoolean,
                    Version = row[n + 2].AsInt64,
                };
                Track(entry);
            }
            entry.Flags = [.. row[(n + 3)..].Select(v => !v.IsNull && v.AsBoolean)];
            result.Add(entry);
        }
        return result;
    }

    /// <summary>Marks a tracked object for deletion (403 without Delete permission on the type).</summary>
    public void Delete(SessionEntry entry)
    {
        EnsureOpen();
        if (!Permissions.For(entry.Entity).CanDelete)
            throw KeelForbiddenException.For(Keel.Runtime.I18n.MessageCodes.ForbiddenDelete, entry.Entity);
        if (entry.State == SessionObjectState.New) entry.Discarded = true;
        entry.State = SessionObjectState.Deleted;
        entry.DeleteOrder = ++_deleteOrder;
    }

    public long? GetVersion(object obj) => Entry(obj).Version;

    public void ExpectVersion(object obj, long version) => ExpectVersion(Entry(obj), version);

    /// <summary>Optimistic concurrency (see <see cref="IKeelSession.ExpectVersion"/>): 409 when the loaded version differs.</summary>
    public void ExpectVersion(SessionEntry entry, long version)
    {
        if (entry.State == SessionObjectState.New) throw new InvalidOperationException("A new object has no version.");
        if (entry.Version != version) throw new KeelConcurrencyException();
        entry.ExpectedVersion = version;
    }

    // ----------------------------------------------------------------- plumbing

    /// <summary>Runs a read statement in the session's transaction.</summary>
    internal async ValueTask<List<TypedValue[]>> ReadAsync(SqlCommandSpec spec, CancellationToken cancellationToken)
    {
        var (connection, transaction) = await BeginAsync(cancellationToken);
        return await PostgresExecutor.ReadAllAsync(connection, transaction, spec, cancellationToken);
    }

    /// <summary>A referenced member value as trusted code sees it (rule evaluation).</summary>
    internal async ValueTask<object?> ReadReferenceAsync(ResolvedField field, Guid key, CancellationToken cancellationToken)
    {
        var (connection, transaction) = await BeginAsync(cancellationToken);
        return await Executor.ReadReferenceAsSystemAsync(connection, transaction, field, key, Context, cancellationToken);
    }

    private void Track(SessionEntry entry)
    {
        _byKey[(entry.Entity.Id, entry.Key)] = entry;
        _byObject[entry.Object] = entry;
        _entries.Add(entry);
    }

    private static EntityDescriptor RequireStored(EntityDescriptor entity)
    {
        if (entity.Kind != EntityKind.Entity || entity.Key is null || entity.Type is null)
            throw new NotSupportedException($"'{entity.Id}' is not a stored entity: sessions handle PostgreSQL entities only.");
        return entity;
    }

    private void EnsureOpen()
    {
        if (_completed) throw new InvalidOperationException("The session has already been committed or failed; create a new session.");
    }

    /// <summary>Opens the connection and transaction (tenant / user set transaction-locally) on first use.</summary>
    private async ValueTask<(NpgsqlConnection, NpgsqlTransaction)> BeginAsync(CancellationToken cancellationToken)
    {
        if (_connection is not null) return (_connection, _transaction!);
        var connection = await Executor.DataSource.OpenConnectionAsync(cancellationToken);
        try
        {
            var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using (var batch = new NpgsqlBatch(connection, transaction))
            {
                batch.BatchCommands.Add(Executor.DataSource.ContextCommand(Context));
                await batch.ExecuteNonQueryAsync(cancellationToken);
            }
            _connection = connection;
            _transaction = transaction;
            return (connection, transaction);
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        _completed = true;
        if (_transaction is not null) await _transaction.DisposeAsync(); // rolls back when not committed
        if (_connection is not null) await _connection.DisposeAsync();
        _transaction = null;
        _connection = null;
    }
}

internal static partial class SessionLog
{
    [LoggerMessage(EventId = 20, Level = LogLevel.Information, Message = "Keel system session opened for tenant {TenantId}: {Reason}")]
    public static partial void SystemSession(ILogger logger, Guid tenantId, string reason);

    [LoggerMessage(EventId = 21, Level = LogLevel.Error, Message = "Keel OnSaved logic of {EntityId} failed after the commit.")]
    public static partial void SavedFailed(ILogger logger, string entityId, Exception exception);
}
