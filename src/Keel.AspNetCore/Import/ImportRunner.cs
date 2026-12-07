using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Keel.AspNetCore.Http;
using Keel.Criteria;
using Keel.Data.Postgres;
using Keel.Data.Postgres.Import;
using Keel.Metadata;
using Keel.Runtime;
using Keel.Runtime.Diagnostics;
using Keel.Runtime.I18n;
using Keel.Runtime.Import;
using Keel.Runtime.Query;
using Keel.Runtime.Sql;
using Keel.Security;
using Microsoft.Extensions.Logging;

namespace Keel.AspNetCore.Import;

internal enum ImportMode : byte { Preview, ValidOnly, AllOrNothing }

/// <summary>
/// Pass 2, shared by preview and commit. Per batch of <c>BatchSize</c> rows: a caller session (<see cref="KeelSession.DryRun"/> for preview),
/// the match targets preloaded as plain caller loads (read predicate; locked at commit), then per row in file order an update of the
/// members whose value differs, or a create, written with <see cref="KeelSession.FlushAsync"/> — exactly the POST / PATCH pipeline
/// (logic, permissions, scopes, validation, references, constraints) inside a savepoint. Client errors become row or cell messages;
/// timeouts, cancellation and non-Keel exceptions abort the run (a bug is never turned into a row error). Preview rolls every batch
/// back; validOnly commits each batch with the job's progress row in the same transaction; allOrNothing keeps one session and commits
/// only when no row failed.
/// </summary>
internal sealed partial class ImportRunner(KeelCall call, ImportPlan plan, ImportJob job, ImportMode mode, ImportStream stream,
    ImportReport? preview, string? reason)
{
    private readonly ImportReport _report = plan.Report;
    private int _committed;

    public ImportReport Report => _report;
    public int Committed => _committed;
    public bool RolledBack { get; private set; }

    public ImportResult Result(string status) => new(status, ModeName(mode), _report.Count(RowStatus.New), _report.Count(RowStatus.Update),
        _report.Count(RowStatus.Unchanged), _report.Count(RowStatus.Failed) + _report.Count(RowStatus.Error), _report.Count(RowStatus.Skipped), _committed);

    public static string ModeName(ImportMode mode) => mode switch
    {
        ImportMode.ValidOnly => "validOnly",
        ImportMode.AllOrNothing => "allOrNothing",
        _ => "preview",
    };

    public async Task RunAsync(CancellationToken ct)
    {
        var started = Stopwatch.GetTimestamp();
        var rows = plan.Rows;
        _report.Status = new char[rows.Count];
        Array.Fill(_report.Status, mode == ImportMode.Preview ? RowStatus.Error : RowStatus.Skipped);
        var batchSize = call.Runtime.Options.Import.BatchSize;
        KeelSession? atomic = null;
        try
        {
            for (var start = 0; start < rows.Count; start += batchSize)
            {
                var batch = rows.GetRange(start, Math.Min(batchSize, rows.Count - start));
                var last = start + batch.Count >= rows.Count;
                var session = atomic ?? Open();
                if (mode == ImportMode.AllOrNothing) atomic = session;
                try
                {
                    var targets = await PreloadAsync(session, batch, ct);
                    foreach (var row in batch) await ProcessAsync(session, row, targets, ct);
                    if (mode == ImportMode.ValidOnly)
                    {
                        var done = batch.Count(r => _report.Status[r.Ordinal] is RowStatus.New or RowStatus.Update);
                        _committed += done;
                        Finish(session, last);
                        await session.CommitAsync(ct);
                    }
                }
                finally
                {
                    if (mode != ImportMode.AllOrNothing) await session.DisposeAsync();
                }
                await stream.SendAsync("progress", w => Progress(w, start + batch.Count), ct);
            }
            if (atomic is not null)
            {
                if (_report.Status.Any(c => c is RowStatus.Failed or RowStatus.Error)) RolledBack = true;
                else
                {
                    _committed = _report.Count(RowStatus.New) + _report.Count(RowStatus.Update);
                    Finish(atomic, last: true);
                    await atomic.CommitAsync(ct);
                }
            }
        }
        finally
        {
            if (atomic is not null) await atomic.DisposeAsync();
            Record(started);
        }
    }

    private KeelSession Open()
    {
        var session = call.OpenSession();
        session.DryRun = mode == ImportMode.Preview;
        session.FirstObjectErrorsByMember = false;
        session.AuditReason = reason ?? "Import: " + job.FileName;
        return session;
    }

    /// <summary>Progress row (and, with the last batch, the <c>Keel.Import</c> audit row) in the commit transaction.</summary>
    private void Finish(KeelSession session, bool last)
    {
        var result = Result(last ? "committed" : "committing");
        session.AddCommitCommand(PgImportStore.ProgressCommand(call.User.TenantId, call.User.UserId, job.Id, _report.ToJson(), result.ToJson()));
        if (!last) return;
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartArray();
            w.WriteStartObject();
            w.WriteString("a", "$import");
            w.WriteString("entity", plan.Entity.Id);
            w.WriteString("import", job.Id);
            w.WriteString("file", job.FileName);
            w.WriteString("sha256", Convert.ToHexStringLower(job.Sha256));
            w.WriteString("mode", ModeName(mode));
            w.WriteNumber("created", result.Created);
            w.WriteNumber("updated", result.Updated);
            w.WriteNumber("unchanged", result.Unchanged);
            w.WriteNumber("failed", result.Failed);
            w.WriteNumber("skipped", result.Skipped);
            w.WriteEndObject();
            w.WriteEndArray();
        }
        session.RecordImportAudit(job.Id, System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan));
    }

    private void Progress(Utf8JsonWriter w, int done)
    {
        w.WriteNumber("done", done);
        w.WriteNumber("new", _report.Count(RowStatus.New));
        w.WriteNumber("update", _report.Count(RowStatus.Update));
        w.WriteNumber("unchanged", _report.Count(RowStatus.Unchanged));
        var processed = _report.Status.AsSpan(0, done);
        var errors = 0;
        foreach (var c in processed) if (c is RowStatus.Error or RowStatus.Failed) errors++;
        w.WriteNumber("error", errors);
        if (mode == ImportMode.ValidOnly) w.WriteNumber("committed", _committed);
    }

    /// <summary>The match targets of a batch: plain caller loads (read predicate), locked at commit. Key text → entry.</summary>
    private async Task<Dictionary<string, SessionEntry>> PreloadAsync(KeelSession session, List<PlanRow> batch, CancellationToken ct)
    {
        var result = new Dictionary<string, SessionEntry>(StringComparer.Ordinal);
        if (plan.Match is not { } match) return result;
        var keys = batch.Where(r => r.MatchKey is not null && !r.HasError).Select(r => r.MatchKey!).Distinct(StringComparer.Ordinal).ToList();
        if (keys.Count == 0) return result;
        var member = match.Member;
        SessionLoad load = plan.MatchById
            ? new SessionLoad { Ids = [.. keys.Select(Guid.Parse)], Take = keys.Count, Lock = mode != ImportMode.Preview }
            : new SessionLoad
            {
                Filter = Crit.In(member.Name, [.. keys.Select(k => member.DataType is DataType.Int32 or DataType.Int64
                    ? Operand.Of(long.Parse(k, CultureInfo.InvariantCulture)) : Operand.Of(k))]),
                Take = keys.Count,
                Lock = mode != ImportMode.Preview,
            };
        foreach (var entry in await session.LoadManyAsync(plan.Entity, load, ct))
            if (KeyText(entry.BaselineValues[member.Index]) is { } key) result[key] = entry;
        return result;
    }

    private static string? KeyText(TypedValue v) => v.IsNull ? null : v.Type switch
    {
        DataType.String => v.AsString,
        DataType.Int32 => v.AsInt32.ToString(CultureInfo.InvariantCulture),
        DataType.Int64 => v.AsInt64.ToString(CultureInfo.InvariantCulture),
        DataType.Guid => v.AsGuid.ToString("D"),
        _ => null,
    };

    private bool PreviewOk(PlanRow row) =>
        preview is not null && row.Ordinal < preview.Status.Length && preview.Status[row.Ordinal] is RowStatus.New or RowStatus.Update or RowStatus.Unchanged;

    private async Task ProcessAsync(KeelSession session, PlanRow row, Dictionary<string, SessionEntry> targets, CancellationToken ct)
    {
        var status = _report.Status;
        if (mode == ImportMode.ValidOnly && !PreviewOk(row))
        {
            status[row.Ordinal] = RowStatus.Skipped;
            if (preview is not null && preview.Errors.TryGetValue(row.Number, out var earlier) && !_report.Errors.ContainsKey(row.Number))
                _report.Errors[row.Number] = earlier;
            return;
        }
        var failed = mode == ImportMode.Preview ? RowStatus.Error : RowStatus.Failed;
        if (row.HasError) { status[row.Ordinal] = failed; return; }
        var entity = plan.Entity;
        var n = entity.Members.Count;
        var values = new object?[n];
        var present = new bool[n];
        var messages = _report.For(row.Number);
        SessionEntry entry;
        bool isNew;
        if (row.MatchKey is { } key && targets.TryGetValue(key, out var existing))
        {
            if (!existing.CanWrite) { Fail(row, null, ImportMessageCodes.NotWritable); return; }
            if (preview is not null && preview.Versions.TryGetValue(key, out var version))
            {
                try { session.ExpectVersion(existing, version); }
                catch (KeelConcurrencyException) { Fail(row, null, ImportMessageCodes.ChangedSincePreview); return; }
            }
            if (mode == ImportMode.Preview && existing.Version is { } loaded) _report.Versions[key] = loaded;
            var any = false;
            var denied = false;
            for (var j = 0; j < plan.Columns.Count; j++)
            {
                var c = plan.Columns[j];
                var cell = row.Cells[j];
                if (c.IsMatch || !cell.Supplied) continue;
                if (TypedValue.FromObject(c.Member.DataType, cell.Value).Equals(existing.BaselineValues[c.Member.Index])) continue;
                if (!c.Access.HasFlag(ImportAccess.Write)) { denied = true; Forbidden(row, c); continue; }
                values[c.Member.Index] = cell.Value;
                present[c.Member.Index] = true;
                any = true;
            }
            if (denied) { status[row.Ordinal] = failed; return; }
            if (!any) { status[row.Ordinal] = RowStatus.Unchanged; return; }
            session.Apply(existing, values, present);
            (entry, isNew) = (existing, false);
        }
        else
        {
            if (plan.MatchById && row.MatchKey is not null)
            {
                Fail(row, plan.Match!.Index, ImportMessageCodes.NotFound, ("member", call.Text.Member(plan.Match.Member)));
                return;
            }
            if (!call.Permissions.For(entity).CanCreate)
            {
                messages.Add("", KeelProblem.Localize(KeelForbiddenException.For(MessageCodes.ForbiddenCreate, entity), call.Text, call.Runtime.Registry),
                    MessageCodes.ForbiddenCreate);
                status[row.Ordinal] = failed;
                return;
            }
            var denied = false;
            for (var j = 0; j < plan.Columns.Count; j++)
            {
                var c = plan.Columns[j];
                var cell = row.Cells[j];
                if (!cell.Supplied || c.Member.IsKey) continue;
                if (!c.Access.HasFlag(ImportAccess.Create))
                {
                    if (c.IsMatch) continue; // a match-only import key is not written
                    denied = true;
                    Forbidden(row, c);
                    continue;
                }
                values[c.Member.Index] = cell.Value;
                present[c.Member.Index] = true;
            }
            if (denied) { status[row.Ordinal] = failed; return; }
            entry = session.Create(entity);
            session.Apply(entry, values, present);
            isNew = true;
        }
        try
        {
            await session.FlushAsync(entry, ct);
            status[row.Ordinal] = isNew ? RowStatus.New : RowStatus.Update;
        }
        catch (KeelException ex) when (IsRowError(ex))
        {
            session.Revert(entry); // the failed row leaves no trace for later rows (new: untracked; update: back to its stored values)
            Record(row, ex);
            status[row.Ordinal] = failed;
        }
    }

    private static bool IsRowError(KeelException ex) =>
        ex is KeelQueryException or KeelForbiddenException or KeelConflictException or KeelConcurrencyException;

    private void Forbidden(PlanRow row, PlanColumn c)
    {
        var ex = KeelForbiddenException.ForMember(MessageCodes.ForbiddenMember, c.Member);
        _report.For(row.Number).Add(RowMessages.Column(c.Index), KeelProblem.Localize(ex, call.Text, call.Runtime.Registry), ex.Code);
    }

    private void Fail(PlanRow row, int? column, string code, params (string, string)[] args)
    {
        _report.For(row.Number).Add(RowMessages.Column(column), ImportPlan.Message(call, code, args), code);
        _report.Status[row.Ordinal] = mode == ImportMode.Preview ? RowStatus.Error : RowStatus.Failed;
    }

    /// <summary>Maps a client error of a row's flush to cell (mapped member) or row-level messages.</summary>
    private void Record(PlanRow row, KeelException ex)
    {
        var messages = _report.For(row.Number);
        PlanColumn? ColumnOf(string? member) => member is null ? null : plan.Columns.Find(c => c.Member.Name == member);
        switch (ex)
        {
            case KeelValidationException v:
                foreach (var (member, list) in v.Errors)
                {
                    var column = ColumnOf(member);
                    var codes = v.ErrorCodes?.GetValueOrDefault(member);
                    for (var i = 0; i < list.Length; i++)
                    {
                        var code = codes is not null && i < codes.Length ? codes[i] : null;
                        if (column is not null) messages.Add(RowMessages.Column(column.Index), list[i], code);
                        else if (member.Length == 0 || plan.Entity.FindMember(member) is not { } m) messages.Add("", list[i], code);
                        else messages.Add("", call.Text.Member(m) + ": " + list[i], code);
                    }
                }
                return;
            case KeelConcurrencyException:
                messages.Add("", ImportPlan.Message(call, ImportMessageCodes.ChangedSincePreview), ImportMessageCodes.ChangedSincePreview);
                return;
        }
        var text = KeelProblem.Localize(ex, call.Text, call.Runtime.Registry);
        PlanColumn? target = null;
        if (ex is KeelForbiddenException && ex.Args.FirstOrDefault(a => a.Kind == MessageArgKind.Member) is { Value: { } memberId })
            target = plan.Columns.Find(c => c.Member.Id == memberId);
        else if (ex.Code == MessageCodes.MissingReference)
        {
            var refs = plan.Columns.Where((c, j) => c.Member.ReferenceEntityId is not null && !c.Member.IsKey && row.Cells[j] is { Supplied: true, Value: not null }).ToList();
            if (refs.Count == 1) target = refs[0];
        }
        else if (ex is KeelQueryException { Field: { } field }) target = ColumnOf(field);
        messages.Add(RowMessages.Column(target?.Index), text, ex.Code);
    }

    private void Record(long started)
    {
        var phase = mode == ImportMode.Preview ? "preview" : "commit";
        if (KeelInstrumentation.ImportDuration.Enabled)
            KeelInstrumentation.ImportDuration.Record(Stopwatch.GetElapsedTime(started).TotalSeconds, new KeyValuePair<string, object?>("keel.import.phase", phase));
        if (KeelInstrumentation.ImportRows.Enabled)
            foreach (var c in new[] { RowStatus.New, RowStatus.Update, RowStatus.Unchanged, RowStatus.Error, RowStatus.Skipped, RowStatus.Failed })
                if (_report.Count(c) is > 0 and var count)
                    KeelInstrumentation.ImportRows.Add(count, new(KeelInstrumentation.EntityTag, plan.Entity.Id),
                        new("keel.import.outcome", RowStatus.Name(c)), new("keel.import.phase", phase));
        if (mode == ImportMode.Preview)
            LogPreview(call.Runtime.Logger, call.User.UserId, plan.Entity.Id, plan.Rows.Count, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }

    [LoggerMessage(EventId = 103, Level = LogLevel.Information,
        Message = "Import preview by {UserId} into {EntityId}: {Rows} rows in {DurationMs:F0} ms.")]
    private static partial void LogPreview(ILogger logger, Guid userId, string entityId, int rows, double durationMs);
}
