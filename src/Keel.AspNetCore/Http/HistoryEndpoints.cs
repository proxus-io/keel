using System.Globalization;
using Keel.Runtime;
using Keel.Runtime.I18n;
using Keel.Runtime.Audit;

namespace Keel.AspNetCore.Http;

/// <summary>
/// <c>GET /api/data/{entityId}/{id}/history?take=50&amp;before=&lt;cursor&gt;</c>: the change history of one object (and its aggregated
/// parts), newest first.
/// <list type="number">
/// <item>Telemetry ⇒ 400; an entity that is not audited ⇒ 404 "Unknown entity." (as unknown).</item>
/// <item>No history access (<see cref="Keel.Runtime.Security.EffectivePermissions.CanReadHistory"/>) ⇒ 403; under view-as the
/// administrator's own roles must allow it too (a <c>DenyHistory</c> of the administrator wins).</item>
/// <item>Missing, unreadable or foreign-tenant object ⇒ the same 404 as <c>GET {id}</c> (also for deleted objects).</item>
/// <item>Entries of aggregated parts are kept only where the caller may read the part (<see cref="ReadablePartsAsync"/>).</item>
/// <item>Rows are trimmed per caller (<see cref="HistoryTrimmer"/>): unreadable members removed, Sensitive members masked; reference
/// captions only for readable targets (<c>references</c>).</item>
/// </list>
/// </summary>
internal static class HistoryEndpoints
{
    public const int DefaultTake = 50, MaxTake = 200;

    public static async Task GetAsync(KeelCall call)
    {
        var entity = DataEndpoints.RequireEntity(call);
        if (!call.Runtime.Options.Audit.IsAudited(entity)) throw new KeelNotFoundException("Unknown entity.");
        var id = call.ObjectId();
        // Under view-as the administrator's own DenyHistory still applies (deny wins over administrative, also when viewing as others).
        var admin = call.ViewAs is { } viewAs ? call.Runtime.Security.For(viewAs.AdminRoles) : null;
        if (!call.Permissions.CanReadHistory(entity) || admin?.CanReadHistory(entity) == false)
            throw KeelForbiddenException.For(MessageCodes.ForbiddenHistory, entity);
        var query = call.Http.Request.Query;
        var take = DefaultTake;
        if (query["take"] is { Count: > 0 } t
            && (!int.TryParse(t.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out take) || take is < 1 or > MaxTake))
            throw new KeelQueryException($"'take' must be 1..{MaxTake}.");
        (DateTimeOffset, long, int)? before = null;
        if (query["before"] is { Count: > 0 } b)
        {
            if (!HistoryJson.TryParseCursor(b.ToString(), out var cursor)) throw new KeelQueryException("Invalid 'before' cursor.");
            before = cursor;
        }

        var postgres = call.Runtime.Postgres;
        var permissions = call.Permissions.For(entity);
        var readable = await postgres.ReadRowsAsync(postgres.Compiler.BuildReadableKeys(entity, [id], permissions, call.Context), call.Context, call.Aborted);
        if (readable.Count == 0) throw new KeelNotFoundException();

        var records = await postgres.ReadHistoryAsync(call.Context, entity.Id, id, before, take + 1, call.Aborted);
        var page = records.Count > take ? records.GetRange(0, take) : records;
        var next = records.Count > take ? HistoryJson.Cursor(page[^1]) : null;
        var trimmer = new HistoryTrimmer(call.Runtime.Registry, call.Permissions);
        var entries = trimmer.Trim(await ReadablePartsAsync(call, admin, entity, id, page));

        var references = new Dictionary<string, Dictionary<Guid, string?>>(StringComparer.Ordinal);
        foreach (var (targetId, ids) in trimmer.References)
        {
            var target = call.Runtime.Registry.Get(targetId);
            var tp = call.Permissions.For(target);
            var map = new Dictionary<Guid, string?>();
            references[targetId] = map;
            if (!tp.CanRead || target.Key is null) continue;
            foreach (var chunk in ids.Chunk(500))
            {
                var rows = await postgres.ReadRowsAsync(postgres.Compiler.BuildDisplays(target, chunk, tp, call.Context), call.Context, call.Aborted);
                foreach (var row in rows) map[row[0].AsGuid] = row.Length > 1 && !row[1].IsNull ? row[1].ToString() : null;
            }
        }

        await using var response = new JsonResponse();
        HistoryJson.Write(response.Writer, entries, references, next);
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    /// <summary>
    /// Drops the page's entries of aggregated parts the caller may not read: the owner's collection of the part must be readable
    /// (<see cref="Keel.Runtime.Security.EffectivePermissions.CanReadCollection"/>), the part's history not denied
    /// (<see cref="Keel.Runtime.Security.EffectivePermissions.CanReadPartHistory"/>) and the part object readable now (its read predicate,
    /// <c>BuildReadableKeys</c>). A part that no longer exists is kept only when the part's read predicate is constant TRUE: otherwise its
    /// readability can no longer be decided, so its entries are dropped (fail closed).
    /// </summary>
    private static async Task<List<AuditRecord>> ReadablePartsAsync(KeelCall call, Keel.Runtime.Security.EffectivePermissions? admin,
        Keel.Metadata.EntityDescriptor owner, Guid id, List<AuditRecord> page)
    {
        var parts = page.Where(r => !(r.EntityId == owner.Id && r.ObjectId == id)).GroupBy(r => r.EntityId, StringComparer.Ordinal).ToList();
        if (parts.Count == 0) return page;
        var postgres = call.Runtime.Postgres;
        var keep = new HashSet<(string, Guid)>();
        foreach (var group in parts)
        {
            if (call.Runtime.Registry.Find(group.Key) is not { Key: not null } part) continue;
            var collection = owner.Collections.FirstOrDefault(c => c.IsAggregated && c.ElementEntityId == part.Id);
            if (collection is null || !call.Permissions.CanReadCollection(collection) || !call.Permissions.CanReadPartHistory(part)
                || admin?.CanReadPartHistory(part) == false) continue;
            var p = call.Permissions.For(part);
            var ids = group.Select(r => r.ObjectId).Distinct().ToList();
            if (p.ReadPredicate is Keel.Criteria.ConstantNode { Value: true })
            {
                foreach (var partId in ids) keep.Add((part.Id, partId));
                continue;
            }
            foreach (var chunk in ids.Chunk(500))
                foreach (var row in await postgres.ReadRowsAsync(postgres.Compiler.BuildReadableKeys(part, chunk, p, call.Context), call.Context, call.Aborted))
                    keep.Add((part.Id, row[0].AsGuid));
        }
        return [.. page.Where(r => (r.EntityId == owner.Id && r.ObjectId == id) || keep.Contains((r.EntityId, r.ObjectId)))];
    }
}
