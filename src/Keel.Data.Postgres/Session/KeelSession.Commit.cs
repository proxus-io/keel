using Keel.Logic;
using Keel.Metadata;
using Keel.Runtime;
using Keel.Runtime.Diagnostics;
using Keel.Runtime.Query;
using Keel.Runtime.Sql;

namespace Keel.Data.Postgres;

public sealed partial class KeelSession
{
    /// <summary>Entity logic may cascade (OnSaving changing other objects); more rounds than this means a loop.</summary>
    public const int MaxLogicRounds = 16;

    /// <summary>Objects inserted, updated or deleted by the commit.</summary>
    public int Affected { get; private set; }

    /// <summary>
    /// Commits the unit of work:
    /// <list type="number">
    /// <item>Snapshots every tracked object: changes so far are the caller's (request body, action code).</item>
    /// <item>Runs OnDeleting (vetoes ⇒ validation error; then the delete behaviors of references to the object: cascade / set null,
    /// see <see cref="CascadeAsync"/>; restrict is checked once the rounds settle) and OnSaving for new / changed / deleted objects, repeating for objects the
    /// logic touched, at most <see cref="MaxLogicRounds"/> rounds; each object's hooks run once. Changes made here are trusted.</item>
    /// <item>Assigns <see cref="AutoNumberAttribute"/> numbers (new objects, or objects of the granted transition) that are still empty,
    /// in this transaction (see <see cref="AssignNumbersAsync"/>); the assigned values are trusted.</item>
    /// <item>Validates every new or changed object (annotations of written members, [Unique], [RuleCriteria], EntityLogic.Validate)
    /// and deleted objects ([RuleCriteria] with Context=Delete); all errors are reported together (400).</item>
    /// <item>Writes inserts (references between new objects first), updates (changed and body-supplied members only) and deletes
    /// through the permission-checked SQL of the generic API (403/404/400 as there), commits, then runs OnSaved.</item>
    /// </list>
    /// Any failure rolls the whole transaction back; the session cannot be used afterwards. Changes written earlier by
    /// <see cref="FlushAsync"/> are journaled (audit, outbox, change events, file links) and get OnSaved here, with this commit's own.
    /// </summary>
    public async ValueTask CommitAsync(CancellationToken cancellationToken = default)
    {
        EnsureOpen();
        if (DryRun) throw new InvalidOperationException("A dry-run session cannot be committed.");
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        using var activity = KeelInstrumentation.Source.StartActivity("keel session.commit");
        activity?.SetTag("keel.session.system", IsSystem);
        List<Work> committed;
        var outbox = false;
        Runtime.Live.LiveBatch? live = null;
        try
        {
            var (work, files) = await WritePipelineAsync(cancellationToken);
            if (files is not null) _flushedFiles.Add(files);
            committed = _flushed.Count == 0 ? work : [.. _flushed, .. work];
            (outbox, live) = await JournalAsync(committed, _flushedFiles, cancellationToken);
            if (_transaction is not null) await _transaction.CommitAsync(cancellationToken);
            _completed = true;
        }
        catch (Exception ex)
        {
            _completed = true;
            KeelInstrumentation.Fail(activity, ex);
            RecordCommit(started, ex);
            if (_transaction is not null) await _transaction.RollbackAsync(CancellationToken.None);
            throw;
        }
        if (outbox) Executor.Journal.Signal.Pulse();
        // Local transport: published only after a successful COMMIT (the Postgres transport's NOTIFY is transactional itself).
        if (live is not null && Executor.Journal.Live == Runtime.Live.LiveTransport.Local) Executor.Journal.LocalSink?.Publish(live);
        activity?.SetTag("keel.session.affected", committed.Count);
        if (Executor.BusinessTimeChanged is { } changed && committed.Any(static w => w.Entry.Entity.Members.Any(static m => m.TimeZone || m.WorkCalendar)))
            changed(User.TenantId);
        RecordCommit(started, null);
        await RunSavedAsync(committed, activity, cancellationToken);
    }

    /// <summary>
    /// The write pipeline shared by <see cref="CommitAsync"/> and <see cref="FlushAsync"/> (changes tracked since the last flush):
    /// snapshot (caller changes) → logic rounds (trusted changes) → restrict → write set → file checks → validation → writes. No
    /// journal, no COMMIT. Returns the written work (journal facts captured at write time) and the file changes.
    /// </summary>
    private async ValueTask<(List<Work> Work, FileLinks? Files)> WritePipelineAsync(CancellationToken cancellationToken)
    {
        foreach (var e in _entries) e.AtCommit = e.Current();
        await RunLogicAsync(cancellationToken);
        await CheckRestrictAsync(cancellationToken);
        await AssignNumbersAsync(cancellationToken);
        var work = new List<Work>();
        foreach (var e in _entries)
        {
            if (e.Discarded) continue;
            if (e.State == SessionObjectState.Deleted) { work.Add(new Work(e, e.Baseline, [], [])); continue; }
            var final = e.Current();
            var isNew = e.State == SessionObjectState.New;
            if (!isNew && !e.Forced.Any(f => f) && SessionEntry.Same(final, e.Baseline)) continue;
            var (write, trusted) = WriteSet(e, final);
            work.Add(new Work(e, final, write, trusted));
        }
        if (work.Count > 0 || _flushed.Count > 0 || _pendingAudit.Count > 0 || _pendingLive.Count > 0) EnsureWritable();
        var files = work.Count > 0 ? await FileLinks.PrepareAsync(this, work, cancellationToken) : null;
        await SessionValidator.ValidateAsync(this, work, files, cancellationToken);
        if (work.Count > 0) await WriteAsync(work, cancellationToken);
        return (work, files);
    }

    /// <summary>Audit rows, outbox events and change notifications of the commit (<see cref="CommitJournal"/>): one batch in the
    /// commit transaction. Returns whether outbox rows were written and the commit's real-time change batch.</summary>
    private async ValueTask<(bool Outbox, Runtime.Live.LiveBatch? Live)> JournalAsync(List<Work> work, List<FileLinks> files, CancellationToken cancellationToken)
    {
        if (work.Count == 0 && _pendingAudit.Count == 0 && _pendingLive.Count == 0 && _commitCommands.Count == 0) return (false, null);
        var (commands, outbox, live) = Executor.Journal.Build(this, work, _pendingAudit, _pendingLive);
        foreach (var f in files)
        {
            commands.AddRange(f.Commands(this, Executor.Journal));
            outbox |= f.WritesOutbox(Executor.Journal);
        }
        commands.AddRange(_commitCommands);
        if (commands.Count == 0) return (false, live);
        var (connection, transaction) = await BeginAsync(cancellationToken);
        await using var batch = new Npgsql.NpgsqlBatch(connection, transaction);
        foreach (var c in commands) batch.BatchCommands.Add(c);
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var span = KeelInstrumentation.StartStatement(PostgresExecutor.Db, "keel journal");
        try
        {
            await batch.ExecuteNonQueryAsync(cancellationToken);
            KeelInstrumentation.EndStatement(span, PostgresExecutor.Db, "keel journal", started, commands.Count);
        }
        catch (Exception ex)
        {
            KeelInstrumentation.EndStatement(span, PostgresExecutor.Db, "keel journal", started, error: ex);
            throw;
        }
        return (outbox, live);
    }

    /// <summary>Runs a <c>keel.file</c> read (<see cref="FileLinks"/>) in the session transaction.</summary>
    internal async ValueTask<List<Files.StoredFile>> ReadFilesAsync(Npgsql.NpgsqlBatchCommand command, CancellationToken cancellationToken)
    {
        var (connection, transaction) = await BeginAsync(cancellationToken);
        await using var batch = new Npgsql.NpgsqlBatch(connection, transaction);
        batch.BatchCommands.Add(command);
        await using var reader = await batch.ExecuteReaderAsync(cancellationToken);
        var rows = new List<Files.StoredFile>();
        while (await reader.ReadAsync(cancellationToken)) rows.Add(Files.PgFileStore.Read(reader));
        return rows;
    }

    /// <summary>
    /// Runs framework-owned SQL (e.g. <see cref="Branding.PgBrandingStore"/>) in the session transaction, before <see cref="CommitAsync"/>:
    /// tenant and user are set transaction-locally, so RLS applies. Rows are read with <paramref name="read"/>. Fails for read-only sessions.
    /// </summary>
    internal async ValueTask<List<T>> RunFrameworkAsync<T>(Npgsql.NpgsqlBatchCommand command, Func<Npgsql.NpgsqlDataReader, T> read,
        CancellationToken cancellationToken)
    {
        EnsureOpen();
        EnsureWritable();
        var (connection, transaction) = await BeginAsync(cancellationToken);
        await using var batch = new Npgsql.NpgsqlBatch(connection, transaction);
        batch.BatchCommands.Add(command);
        await using var reader = await batch.ExecuteReaderAsync(cancellationToken);
        var rows = new List<T>();
        while (await reader.ReadAsync(cancellationToken)) rows.Add(read(reader));
        return rows;
    }

    private static void RecordCommit(long started, Exception? error)
    {
        if (!KeelInstrumentation.CommitDuration.Enabled) return;
        var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalSeconds;
        if (error is null) KeelInstrumentation.CommitDuration.Record(elapsed);
        else KeelInstrumentation.CommitDuration.Record(elapsed, new KeyValuePair<string, object?>(KeelInstrumentation.ErrorTypeTag, KeelInstrumentation.ErrorType(error)));
    }

    /// <summary>
    /// One object written by a commit or flush, with the journal facts captured when it was written (a flush rebases the entry
    /// afterwards, so the journal never reads the entry's later state): kind, values before, stored values and row version.
    /// </summary>
    internal sealed record Work(SessionEntry Entry, TypedValue[] Values, bool[] Write, bool[] Trusted)
    {
        public WorkKind Kind { get; } = Entry.State switch
        {
            SessionObjectState.Deleted => WorkKind.Delete,
            SessionObjectState.New => WorkKind.Create,
            _ => WorkKind.Update,
        };
        /// <summary>Loaded (or post-OnCreated) values when the work was built.</summary>
        public TypedValue[] Before { get; } = Entry.Baseline;
        /// <summary>Members that differ from <see cref="Before"/> (or were supplied by the caller); empty for deletes.</summary>
        public IReadOnlyCollection<string> Changed { get; } = Entry.State == SessionObjectState.Deleted ? [] : Entry.ChangedMembers(Values);
        /// <summary>Values stored by the write (RETURNING); null until written.</summary>
        public TypedValue[]? After { get; set; }
        /// <summary>Row version after the write.</summary>
        public long? Version { get; set; } = Entry.Version;
        public bool IsDelete => Kind == WorkKind.Delete;
        public bool IsNew => Kind == WorkKind.Create;
    }

    internal enum WorkKind : byte { Create, Update, Delete }

    private async ValueTask RunLogicAsync(CancellationToken cancellationToken)
    {
        var done = new HashSet<SessionEntry>(ReferenceEqualityComparer.Instance);
        _inLogic = true;
        try
        {
            for (var round = 0; ; round++)
            {
                var pending = _entries.Where(e => !done.Contains(e) && !e.Discarded
                    && (e.State != SessionObjectState.Loaded || e.IsChanged() || e.Forced.Any(f => f))).ToList();
                if (pending.Count == 0) return;
                if (round == MaxLogicRounds)
                    throw new InvalidOperationException($"Entity logic did not settle after {MaxLogicRounds} rounds (cascading changes).");
                foreach (var e in pending)
                {
                    done.Add(e);
                    cancellationToken.ThrowIfCancellationRequested();
                    var logic = Registry.LogicOf(e.Entity.Id);
                    if (e.State == SessionObjectState.Deleted)
                    {
                        var context = new DeleteContext(this, Services, cancellationToken);
                        foreach (var l in logic) await l.Deleting(e.Object, context);
                        if (context.Vetoes.Count > 0)
                            throw new KeelValidationException(new Dictionary<string, string[]> { [e.ErrorPath ?? ""] = [.. context.Vetoes] });
                        await CascadeAsync(e, cancellationToken);
                        continue;
                    }
                    if (logic.Count == 0) continue;
                    var save = new SaveContext(this, Services, e.State == SessionObjectState.New, e.ChangedMembers(e.Current()), cancellationToken);
                    foreach (var l in logic) await l.Saving(e.Object, save);
                }
            }
        }
        finally
        {
            _inLogic = false;
        }
    }

    /// <summary>
    /// Members to write and members whose value is trusted (set by entity logic, not by the caller).
    /// Caller changes: <c>AtCommit ≠ Baseline</c> or body-supplied. Trusted: changed by OnCreated (new objects) or during the logic
    /// rounds, and not changed by the caller; objects loaded or created by logic are trusted entirely.
    /// </summary>
    private (bool[] Write, bool[] Trusted) WriteSet(SessionEntry e, TypedValue[] final)
    {
        var entity = e.Entity;
        var permissions = Permissions.For(entity);
        var n = entity.Members.Count;
        bool[] write = new bool[n], trusted = new bool[n];
        var isNew = e.State == SessionObjectState.New;
        for (var i = 0; i < n; i++)
        {
            var m = entity.Members[i];
            var callerChanged = !e.TrustedOrigin && (e.Forced[i] || (e.AtCommit is { } at && !at[i].Equals(e.Baseline[i])));
            var logicChanged = e.TrustedOrigin
                ? !final[i].Equals(isNew ? e.Pristine![i] : e.Baseline[i])
                : !final[i].Equals(e.AtCommit?[i] ?? e.Baseline[i]) || (isNew && !e.Baseline[i].Equals(e.Pristine![i]));
            trusted[i] = !callerChanged && logicChanged;
            // A state change granted by a transition (or the initial state) is trusted when the member ends at the granted value.
            if (e.Granted?[i] is { } g && !e.Forced[i] && final[i].Equals(g)) trusted[i] = true;
            if (isNew)
                write[i] = m.IsKey || callerChanged || trusted[i] || (!m.ReadOnly && permissions.CanCreateMember(i));
            else
                write[i] = !m.IsKey && (e.Forced[i] || !final[i].Equals(e.Baseline[i]));
        }
        return (write, trusted);
    }

    private async ValueTask WriteAsync(List<Work> work, CancellationToken cancellationToken)
    {
        var (connection, transaction) = await BeginAsync(cancellationToken);
        foreach (var w in InsertOrder(work.Where(w => w.IsNew).ToList()))
        {
            var permissions = Permissions.For(w.Entry.Entity);
            var spec = Compiler.BuildInsert(w.Entry.Entity, w.Values, w.Write, permissions, Context, Options(w));
            var row = await Executor.ExecuteMutationAsync(connection, transaction, spec, permissions, Context,
                "The new object is outside your permitted scope.", cancellationToken, TreeHook(w, connection, transaction, cancellationToken))
                ?? throw new InvalidOperationException("INSERT .. RETURNING produced no row.");
            w.Entry.Stored = w.After = Stored(w.Entry, spec, row);
            w.Version = w.Entry.Version;
            Affected++;
        }
        foreach (var w in work.Where(w => !w.IsNew && !w.IsDelete))
        {
            var entity = w.Entry.Entity;
            if (!w.Write.Any(x => x)) { w.Entry.Stored = w.After = w.Values; continue; }
            if (!w.Entry.CanWrite)
                throw new KeelForbiddenException($"This '{entity.Caption}' object cannot be changed with your permissions.");
            var permissions = Permissions.For(entity);
            var version = w.Entry.ExpectedVersion ?? w.Entry.Version;
            var spec = Compiler.BuildUpdate(entity, w.Entry.Key, w.Values, w.Write, permissions, Context,
                new MutationOptions { Trusted = w.Trusted, ReturnAllMembers = true, ExpectedVersion = version });
            await TreeMoveLockAsync(w, connection, transaction, cancellationToken);
            // The object was loaded readable and writable: no row now means it changed (or vanished) since it was read.
            var row = await Executor.ExecuteMutationAsync(connection, transaction, spec, permissions, Context,
                "The change would move the object outside your write permissions.", cancellationToken,
                TreeHook(w, connection, transaction, cancellationToken))
                ?? throw (version is null ? new KeelNotFoundException() : new KeelConcurrencyException());
            w.Entry.Stored = w.After = Stored(w.Entry, spec, row);
            w.Version = w.Entry.Version;
            Affected++;
        }
        // Newest delete first: cascaded dependents are marked after their owner, so they go before it (foreign keys).
        foreach (var w in work.Where(w => w.IsDelete).OrderByDescending(w => w.Entry.DeleteOrder))
        {
            var entity = w.Entry.Entity;
            if (!w.Entry.CanDelete)
                throw new KeelForbiddenException($"This '{entity.Caption}' object cannot be deleted with your permissions.");
            var version = w.Entry.ExpectedVersion ?? w.Entry.Version;
            var spec = Compiler.BuildDelete(entity, w.Entry.Key, Permissions.For(entity), Context, version);
            if (await PostgresExecutor.ExecuteNonQueryAsync(connection, transaction, spec, cancellationToken) == 0)
                throw version is null ? new KeelNotFoundException() : new KeelConcurrencyException();
            Affected++;
        }
    }

    private static MutationOptions Options(Work w) => new() { Trusted = w.Trusted, ReturnAllMembers = true };

    private static TypedValue[] Stored(SessionEntry entry, SqlCommandSpec spec, TypedValue[] row)
    {
        var entity = entry.Entity;
        var stored = new TypedValue[entity.Members.Count];
        for (var i = 0; i < spec.Columns.Count; i++)
        {
            if (spec.Columns[i] is { Kind: SqlColumnKind.Member, Member: { } m } && ReferenceEquals(m, entity.Members[m.Index])) stored[m.Index] = row[i];
            if (spec.Columns[i].Kind == SqlColumnKind.Version) entry.Version = row[i].AsInt64;
        }
        return stored;
    }

    /// <summary>New objects referenced by other new objects are inserted first (cycles keep tracking order: the FK reports them).</summary>
    private static List<Work> InsertOrder(List<Work> inserts)
    {
        var keys = inserts.Select(w => (w.Entry.Entity.Id, w.Entry.Key)).ToHashSet();
        var done = new HashSet<(string, Guid)>();
        var ordered = new List<Work>(inserts.Count);
        var remaining = new List<Work>(inserts);
        while (remaining.Count > 0)
        {
            var ready = remaining.FirstOrDefault(w => w.Entry.Entity.Members.All(m =>
                m.ReferenceEntityId is not { } target || w.Values[m.Index].IsNull
                || !keys.Contains((target, w.Values[m.Index].AsGuid)) || done.Contains((target, w.Values[m.Index].AsGuid))
                || (target == w.Entry.Entity.Id && w.Values[m.Index].AsGuid == w.Entry.Key))) ?? remaining[0];
            remaining.Remove(ready);
            ordered.Add(ready);
            done.Add((ready.Entry.Entity.Id, ready.Entry.Key));
        }
        return ordered;
    }

    /// <summary>
    /// OnSaved runs after the commit; a failure is logged (Error, event 21), counted (<c>keel.logic.saved_failures</c>) and recorded on the
    /// current activity, but does not fail the request (the data is already stored) and the remaining hooks still run. An
    /// <see cref="OperationCanceledException"/> of a cancelled <paramref name="cancellationToken"/> propagates.
    /// </summary>
    private async ValueTask RunSavedAsync(List<Work> work, System.Diagnostics.Activity? activity, CancellationToken cancellationToken)
    {
        foreach (var w in work.Where(w => !w.IsDelete))
        {
            var logic = Registry.LogicOf(w.Entry.Entity.Id);
            if (logic.Count == 0) continue;
            var context = new SaveContext(this, Services, w.IsNew, w.Changed, cancellationToken);
            foreach (var l in logic)
            {
                try
                {
                    await l.Saved(w.Entry.Object, context);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    if (Logger is not null) SessionLog.SavedFailed(Logger, w.Entry.Entity.Id, ex);
                    KeelInstrumentation.SavedFailures.Add(1, new KeyValuePair<string, object?>(KeelInstrumentation.EntityTag, w.Entry.Entity.Id));
                    activity?.AddEvent(new System.Diagnostics.ActivityEvent("keel.logic.saved_failed",
                        tags: new System.Diagnostics.ActivityTagsCollection { [KeelInstrumentation.EntityTag] = w.Entry.Entity.Id,
                            [KeelInstrumentation.ErrorTypeTag] = KeelInstrumentation.ErrorType(ex) }));
                }
            }
            w.Entry.Saved = true;
        }
    }
}
