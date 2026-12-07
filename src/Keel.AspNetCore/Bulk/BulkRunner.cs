using System.Buffers;
using System.Text.Json;
using Keel.AspNetCore.Http;
using Keel.Data.Postgres;
using Keel.Metadata;
using Keel.Query;
using Keel.Runtime;
using Keel.Runtime.I18n;
using Keel.Runtime.Query;
using Keel.Runtime.Sql;
using Keel.Security;
using Microsoft.Extensions.Logging;

namespace Keel.AspNetCore.Bulk;

/// <summary>Outcome of one selected row.</summary>
public enum BulkRowStatus : byte { Updated, Deleted, Unchanged, Failed, Stale, Forbidden, NotFound }

/// <summary>One row's outcome and its messages (member name or null for object-level, translated text, message code).</summary>
public sealed record BulkRowResult(Guid Id, BulkRowStatus Status, IReadOnlyList<(string? Member, string Text, string? Code)> Messages);

/// <summary>
/// Runs a bulk request exactly like N single-object PATCH / DELETE requests in one <see cref="KeelSession"/> of the caller: the rows are
/// loaded with the caller's read predicate (and locked unless dry run); a row that does not come back is <c>notFound</c> (missing,
/// another tenant's and unreadable ids are the same), a readable row outside the write (delete) predicate is <c>forbidden</c>, a row
/// whose <c>$version</c> differs from the one the client sent is <c>stale</c>. Every other row gets the values (or the delete) and is
/// written with <see cref="KeelSession.FlushAsync"/> in its own SAVEPOINT: entity logic, member and object permissions (also after the
/// change), validation, references, restrict rules. A failing row is reverted and reported with its messages; client errors only —
/// anything else aborts the request (nothing is committed). allOrNothing commits only when no attempted row failed or was stale;
/// validOnly commits the rest; dry run never commits. The commit carries audit (with the reason), outbox and live events, plus one
/// <c>Keel.Bulk</c> audit row summarizing the request.
/// </summary>
internal sealed partial class BulkRunner(KeelCall call, EntityDescriptor entity, BulkRequest request, int maxRows)
{
    /// <summary>Entity id of the summary audit row of a committed bulk request.</summary>
    public const string AuditEntity = "Keel.Bulk";
    private const int LoadChunk = 500;

    private readonly List<BulkRowResult> _rows = [];

    public IReadOnlyList<BulkRowResult> Rows => _rows;
    public string Status { get; private set; } = "preview";
    public int Count(BulkRowStatus status) => _rows.Count(r => r.Status == status);

    public async Task RunAsync(CancellationToken ct)
    {
        var items = request.Items ?? await SelectAsync(ct);
        await using var session = call.OpenSession();
        session.DryRun = request.DryRun;
        session.FirstObjectErrorsByMember = false;
        if (request.Reason is { } reason) session.AuditReason = reason;
        var loaded = new Dictionary<Guid, SessionEntry>(items.Count);
        for (var start = 0; start < items.Count; start += LoadChunk)
        {
            var chunk = items.Skip(start).Take(LoadChunk).Select(i => i.Id).ToList();
            var load = new SessionLoad { Ids = chunk, Take = chunk.Count, Lock = !request.DryRun };
            foreach (var entry in await session.LoadManyAsync(entity, load, ct)) loaded[entry.Key] = entry;
        }
        foreach (var item in items)
            _rows.Add(loaded.TryGetValue(item.Id, out var entry) ? await ProcessAsync(session, item, entry, ct) : Row(item.Id, BulkRowStatus.NotFound, MessageCodes.BulkNotFound));

        var problems = Count(BulkRowStatus.Failed) + Count(BulkRowStatus.Stale);
        var changed = Count(BulkRowStatus.Updated) + Count(BulkRowStatus.Deleted);
        if (request.DryRun) Status = "preview";
        else if (request.Mode == BulkMode.AllOrNothing && problems > 0) Status = "rolledBack";
        else
        {
            if (changed > 0)
            {
                session.RecordFrameworkAudit(AuditEntity, Guid.CreateVersion7(), Runtime.Audit.AuditOp.Action, Summary());
                await session.CommitAsync(ct);
                LogCommitted(call.Runtime.Logger, entity.Id, call.User.UserId, changed, problems);
            }
            Status = "committed";
        }
    }

    /// <summary>"All rows matching the filter": the caller's readable rows (same compilation as a list query / export), capped.</summary>
    private async Task<IReadOnlyList<BulkItem>> SelectAsync(CancellationToken ct)
    {
        var postgres = call.Runtime.Postgres;
        var query = new QueryRequest { Filter = request.Filter, Select = [entity.Key!.Name] };
        var spec = postgres.Compiler.BuildExport(entity, query, call.Permissions.For(entity), call.Context, maxRows);
        var rows = await postgres.ReadRowsAsync(spec.Rows, call.Context, ct);
        if (rows.Count > maxRows) throw BulkRequest.TooMany(maxRows);
        return [.. rows.Select(r => new BulkItem(r[0].AsGuid, null))];
    }

    private async Task<BulkRowResult> ProcessAsync(KeelSession session, BulkItem item, SessionEntry entry, CancellationToken ct)
    {
        if (request.Delete ? !entry.CanDelete : !entry.CanWrite) return Row(item.Id, BulkRowStatus.Forbidden, MessageCodes.BulkNotWritable);
        if (item.Version is { } version)
        {
            try { session.ExpectVersion(entry, version); }
            catch (KeelConcurrencyException ex) { return Failed(item.Id, BulkRowStatus.Stale, ex); }
        }
        if (request.Delete) session.Delete(entry);
        else
        {
            var set = request.Set!;
            if (Unchanged(entry, set)) return new BulkRowResult(item.Id, BulkRowStatus.Unchanged, []);
            session.Apply(entry, set.Values, set.Present);
        }
        try
        {
            await session.FlushAsync(entry, ct);
            return new BulkRowResult(item.Id, request.Delete ? BulkRowStatus.Deleted : BulkRowStatus.Updated, []);
        }
        catch (KeelException ex) when (ex is KeelQueryException or KeelForbiddenException or KeelConflictException or KeelConcurrencyException)
        {
            session.Revert(entry); // later rows never see the failed row's changes
            return Failed(item.Id, ex is KeelConcurrencyException ? BulkRowStatus.Stale : BulkRowStatus.Failed, ex);
        }
    }

    /// <summary>
    /// Every set member already has its value: nothing to write (no audit row, no event). Only when the caller can read every set member:
    /// "unchanged" must not reveal the value of a write-only member, so such rows are always written.
    /// </summary>
    private bool Unchanged(SessionEntry entry, Runtime.Data.EntityBody set)
    {
        var permissions = call.Permissions.For(entity);
        foreach (var m in request.Members)
        {
            if (!permissions.CanReadMember(m.Index)) return false;
            if (!TypedValue.FromObject(m.DataType, set.Values[m.Index]).Equals(entry.BaselineValues[m.Index])) return false;
        }
        return true;
    }

    private BulkRowResult Row(Guid id, BulkRowStatus status, string code) =>
        new(id, status, [(null, call.Text.Message(code, MessageCodes.Template(code)), code)]);

    private BulkRowResult Failed(Guid id, BulkRowStatus status, KeelException ex)
    {
        var messages = new List<(string?, string, string?)>();
        if (ex is KeelValidationException v)
        {
            foreach (var (member, list) in v.Errors)
            {
                var codes = v.ErrorCodes?.GetValueOrDefault(member);
                for (var i = 0; i < list.Length; i++)
                    messages.Add((member.Length == 0 ? null : member, list[i], codes is not null && i < codes.Length ? codes[i] : null));
            }
            return new BulkRowResult(id, status, messages);
        }
        string? target = ex is KeelQueryException { Field: { } field } ? field : null;
        if (ex.Args.FirstOrDefault(a => a.Kind == MessageArgKind.Member) is { Value: { } memberId })
            target = entity.Members.FirstOrDefault(m => m.Id == memberId)?.Name ?? target;
        messages.Add((target, KeelProblem.Localize(ex, call.Text, call.Runtime.Registry), ex.Code));
        return new BulkRowResult(id, status, messages);
    }

    /// <summary><c>[{"a":"$bulk","entity","op","members","mode","updated"|"deleted","unchanged","failed","skipped"}]</c> (names, never values).</summary>
    private string Summary()
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartArray();
            w.WriteStartObject();
            w.WriteString("a", "$bulk");
            w.WriteString("entity", entity.Id);
            w.WriteString("op", request.Delete ? "delete" : "update");
            w.WriteStartArray("members");
            foreach (var m in request.Members) w.WriteStringValue(m.Name);
            w.WriteEndArray();
            w.WriteString("mode", ModeName(request.Mode));
            w.WriteNumber(request.Delete ? "deleted" : "updated", Count(request.Delete ? BulkRowStatus.Deleted : BulkRowStatus.Updated));
            w.WriteNumber("unchanged", Count(BulkRowStatus.Unchanged));
            w.WriteNumber("failed", Count(BulkRowStatus.Failed) + Count(BulkRowStatus.Stale));
            w.WriteNumber("skipped", Count(BulkRowStatus.Forbidden) + Count(BulkRowStatus.NotFound));
            w.WriteEndObject();
            w.WriteEndArray();
        }
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    public static string ModeName(BulkMode mode) => mode == BulkMode.ValidOnly ? "validOnly" : "allOrNothing";

    public static string StatusName(BulkRowStatus status) => status switch
    {
        BulkRowStatus.Updated => "updated",
        BulkRowStatus.Deleted => "deleted",
        BulkRowStatus.Unchanged => "unchanged",
        BulkRowStatus.Failed => "failed",
        BulkRowStatus.Stale => "stale",
        BulkRowStatus.Forbidden => "forbidden",
        _ => "notFound",
    };

    [LoggerMessage(EventId = 110, Level = LogLevel.Information,
        Message = "Bulk change of {EntityId} by {UserId} committed: {Changed} rows changed, {Failed} failed.")]
    private static partial void LogCommitted(ILogger logger, string entityId, Guid userId, int changed, int failed);
}
