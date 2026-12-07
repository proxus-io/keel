using Keel.Runtime.Query;
using Npgsql;

namespace Keel.Data.Postgres;

public sealed partial class KeelSession
{
    private const string FlushSavepoint = "keel_flush";
    private readonly List<Work> _flushed = [];
    private readonly List<FileLinks> _flushedFiles = [];
    private readonly List<NpgsqlBatchCommand> _commitCommands = [];

    /// <summary>
    /// Dry run (import preview): <see cref="CommitAsync"/> throws and the transaction always rolls back on dispose. Entity logic sees it as
    /// <see cref="Keel.Logic.LogicContext.IsDryRun"/> (skip expensive or external work in OnSaving / Validate; OnSaved never runs).
    /// </summary>
    public bool DryRun { get; set; }

    bool Keel.Logic.IKeelSession.IsDryRun => DryRun;

    /// <summary>While a flush runs: the entry whose validation errors are keyed by member (else object-level, see
    /// <see cref="FirstObjectErrorsByMember"/>).</summary>
    internal SessionEntry? ErrorPrimary { get; private set; }

    /// <summary>
    /// Writes the changes tracked since the last flush inside a SAVEPOINT, with the <see cref="CommitAsync"/> pipeline minus the journal
    /// and COMMIT: logic rounds → restrict → write set → files → validation (errors of <paramref name="errorsFor"/> keyed by member) →
    /// writes.
    /// <list type="bullet">
    /// <item>Success: RELEASE; the written work (with its journal facts) is kept for <see cref="CommitAsync"/> (audit, outbox, change
    /// events, file links, OnSaved). Every entry is rebased: baseline = stored values, new → loaded, supplied flags cleared, and no
    /// entry keeps a trusted origin (later caller changes are never trusted).</item>
    /// <item>Failure: ROLLBACK TO SAVEPOINT; entries tracked since the flush started are untracked, earlier entries are restored to their
    /// state before the flush (values, baseline, version, flags) and audit / link records added since then are dropped; the exception
    /// is rethrown and the session stays usable. After non-client failures (timeouts, connection errors) callers should abandon it.</item>
    /// </list>
    /// </summary>
    public async ValueTask FlushAsync(SessionEntry? errorsFor = null, CancellationToken cancellationToken = default)
    {
        EnsureOpen();
        var tracked = _entries.Count;
        var snapshots = new SessionEntry.Snapshot[tracked];
        for (var i = 0; i < tracked; i++) snapshots[i] = _entries[i].Capture();
        var (audit, links, commands, affected, deleteOrder) = (_pendingAudit.Count, _pendingLive.Count, _commitCommands.Count, Affected, _deleteOrder);
        var (connection, transaction) = await BeginAsync(cancellationToken);
        await ExecuteAsync(connection, transaction, "SAVEPOINT " + FlushSavepoint, cancellationToken);
        ErrorPrimary = errorsFor;
        try
        {
            var (work, files) = await WritePipelineAsync(cancellationToken);
            await ExecuteAsync(connection, transaction, "RELEASE SAVEPOINT " + FlushSavepoint, cancellationToken);
            _flushed.AddRange(work);
            if (files is not null) _flushedFiles.Add(files);
            foreach (var w in work)
            {
                if (w.IsDelete) w.Entry.Discarded = true;
                else Rebase(w.Entry, w.After ?? w.Values, w.Version);
            }
            foreach (var e in _entries) e.TrustedOrigin = false;
        }
        catch (Exception ex)
        {
            try
            {
                await ExecuteAsync(connection, transaction, "ROLLBACK TO SAVEPOINT " + FlushSavepoint, CancellationToken.None);
            }
            catch (Exception rollback) when (rollback is NpgsqlException or InvalidOperationException or ObjectDisposedException)
            {
                _completed = true; // the transaction is unusable: so is the session
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(ex);
            }
            for (var i = _entries.Count - 1; i >= tracked; i--)
            {
                var e = _entries[i];
                _byKey.Remove((e.Entity.Id, e.Key));
                _byObject.Remove(e.Object);
                _entries.RemoveAt(i);
            }
            for (var i = 0; i < tracked; i++)
            {
                var e = _entries[i];
                _byObject.Remove(e.Object);
                e.Restore(snapshots[i]);
                _byObject[e.Object] = e;
            }
            _pendingAudit.RemoveRange(audit, _pendingAudit.Count - audit);
            _pendingLive.RemoveRange(links, _pendingLive.Count - links);
            _commitCommands.RemoveRange(commands, _commitCommands.Count - commands);
            Affected = affected;
            _deleteOrder = deleteOrder;
            throw;
        }
        finally
        {
            ErrorPrimary = null;
        }
    }

    /// <summary>
    /// Drops the unflushed changes of a tracked entry (e.g. after its <see cref="FlushAsync"/> failed: a failed flush restores the state
    /// before the flush, which still holds the caller's changes). A new entry is untracked; a loaded one gets back its values of the last
    /// load or successful flush, without supplied flags, grants or an expected version.
    /// </summary>
    public void Revert(SessionEntry entry)
    {
        EnsureOpen();
        ArgumentNullException.ThrowIfNull(entry);
        if (!_byObject.TryGetValue(entry.Object, out var tracked) || !ReferenceEquals(tracked, entry))
            throw new InvalidOperationException("The entry is not tracked by this session.");
        _byObject.Remove(entry.Object);
        if (entry.State == SessionObjectState.New || entry.Discarded)
        {
            _byKey.Remove((entry.Entity.Id, entry.Key));
            _entries.Remove(entry);
            return;
        }
        entry.Object = Runtime.Data.ObjectJson.Materialize(entry.Entity, entry.Baseline);
        _byObject[entry.Object] = entry;
        Array.Clear(entry.Forced);
        entry.Granted = null;
        entry.ExpectedVersion = null;
        if (entry.State == SessionObjectState.Deleted)
        {
            entry.State = SessionObjectState.Loaded;
            entry.DeleteOrder = 0;
        }
    }

    /// <summary>Extra statement executed in the commit's journal batch (same transaction; e.g. an import job's progress row). Not run when
    /// the session rolls back.</summary>
    public void AddCommitCommand(NpgsqlBatchCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        EnsureOpen();
        _commitCommands.Add(command);
    }

    /// <summary>Entity id of the audit rows of imports (<see cref="RecordImportAudit"/>).</summary>
    public const string ImportAuditEntity = "Keel.Import";

    /// <summary>
    /// Records an import commit as an <c>action</c> audit row of entity <see cref="ImportAuditEntity"/> (in the tenant's hash chain,
    /// whatever the audit policy says), written with the commit. <paramref name="changes"/> is the row's JSON
    /// (<c>[{"a":"$import",...}]</c>); the reason is <see cref="AuditReason"/>.
    /// </summary>
    public void RecordImportAudit(Guid importId, string changes)
    {
        ArgumentException.ThrowIfNullOrEmpty(changes);
        _pendingAudit.Add(new PendingAudit(null, importId, Runtime.Audit.AuditOp.Action, changes) { RawEntityId = ImportAuditEntity });
    }

    /// <summary>After a successful flush: the stored values become the entry's unchanged state.</summary>
    private void Rebase(SessionEntry entry, TypedValue[] stored, long? version)
    {
        if (!SessionEntry.Same(stored, entry.Current()))
        {
            _byObject.Remove(entry.Object);
            entry.Object = Runtime.Data.ObjectJson.Materialize(entry.Entity, stored);
            _byObject[entry.Object] = entry;
        }
        entry.Rebase(stored, version);
    }

    private static async ValueTask ExecuteAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
