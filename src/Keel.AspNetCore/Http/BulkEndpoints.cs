using Keel.AspNetCore.Bulk;
using Keel.Runtime;
using Keel.Runtime.Bulk;
using Keel.Runtime.I18n;
using Microsoft.Extensions.DependencyInjection;

namespace Keel.AspNetCore.Http;

/// <summary>
/// <c>POST /api/data/{entityId}/bulk</c> (<see cref="BulkRequest"/>): bulk edit or bulk delete of a list selection through one
/// <see cref="Keel.Data.Postgres.KeelSession"/> (<see cref="BulkRunner"/>). Refused before anything runs: disabled (404), telemetry
/// (400), no <c>$bulk</c> capability / Write / Delete (403 <c>keel.forbidden.bulkEdit</c>), view-as (403, not in the read-only
/// allowlist), body errors (400 / 403 like a PATCH body), more than <c>Keel:Bulk:MaxRows</c> rows (400 <c>bulk.tooManyRows</c>), another
/// run of the caller (429 <c>bulk.concurrent</c>). Response 200:
/// <code>{"status":"committed|rolledBack|preview","mode","dryRun","total","updated"|"deleted","unchanged","failed","stale","forbidden",
///  "notFound","rows":[{"id","status","messages":[{"member"?,"text","code"?}]}]}</code>
/// <c>rows</c> lists the rows that were not changed for a reason (failed, stale, forbidden, notFound), in request order.
/// </summary>
internal static class BulkEndpoints
{
    public static async Task RunAsync(KeelCall call)
    {
        var options = call.Runtime.Options.Bulk;
        if (!options.Enabled) throw new KeelNotFoundException();
        var entity = DataEndpoints.RequireEntity(call);
        var permissions = call.Permissions.For(entity);
        if (!BulkRules.IsBulkEditable(call.Runtime.Registry, entity) || !call.Permissions.CanBulkEditCapability(entity))
            throw KeelForbiddenException.For(MessageCodes.ForbiddenBulkEdit, entity);
        BulkRequest request;
        using (var body = await call.ReadBodyAsync())
            request = BulkRequest.Parse(body.WrittenSpan, call.Runtime.Registry, entity, permissions, options.MaxRows);
        await call.UseObjectSetsAsync(request.Filter);
        if (request.Delete ? !BulkRules.CanBulkDelete(call.Runtime.Registry, call.Permissions, entity)
                           : !BulkRules.CanBulkEdit(call.Runtime.Registry, call.Permissions, entity))
            throw KeelForbiddenException.For(request.Delete ? MessageCodes.ForbiddenDelete : MessageCodes.ForbiddenBulkEdit, entity);
        call.Activity?.SetTag("keel.bulk.op", request.Delete ? "delete" : "update");
        call.Activity?.SetTag("keel.bulk.mode", BulkRunner.ModeName(request.Mode));

        using var lease = call.Http.RequestServices.GetRequiredService<BulkGate>().TryEnter(call.User.TenantId, call.User.UserId, options.MaxConcurrent)
            ?? throw TooMany(call);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(call.Aborted);
        timeout.CancelAfter(options.MaxDuration);
        var runner = new BulkRunner(call, entity, request, options.MaxRows);
        try
        {
            await runner.RunAsync(timeout.Token);
        }
        catch (OperationCanceledException ex) when (timeout.IsCancellationRequested && !call.Aborted.IsCancellationRequested)
        {
            throw new KeelTimeoutException(ex);
        }
        call.Activity?.SetTag("keel.bulk.rows", runner.Rows.Count);

        await using var response = new JsonResponse();
        var w = response.Writer;
        w.WriteStartObject();
        w.WriteString("status", runner.Status);
        w.WriteString("mode", BulkRunner.ModeName(request.Mode));
        w.WriteBoolean("dryRun", request.DryRun);
        w.WriteNumber("total", runner.Rows.Count);
        if (request.Delete) w.WriteNumber("deleted", runner.Count(BulkRowStatus.Deleted));
        else
        {
            w.WriteNumber("updated", runner.Count(BulkRowStatus.Updated));
            w.WriteNumber("unchanged", runner.Count(BulkRowStatus.Unchanged));
        }
        foreach (var s in new[] { BulkRowStatus.Failed, BulkRowStatus.Stale, BulkRowStatus.Forbidden, BulkRowStatus.NotFound })
            w.WriteNumber(BulkRunner.StatusName(s), runner.Count(s));
        w.WriteStartArray("rows");
        foreach (var row in runner.Rows)
        {
            if (row.Status is BulkRowStatus.Updated or BulkRowStatus.Deleted or BulkRowStatus.Unchanged) continue;
            w.WriteStartObject();
            w.WriteString("id", row.Id);
            w.WriteString("status", BulkRunner.StatusName(row.Status));
            w.WriteStartArray("messages");
            foreach (var (member, text, code) in row.Messages)
            {
                w.WriteStartObject();
                if (member is not null) w.WriteString("member", member);
                w.WriteString("text", text);
                if (code is not null) w.WriteString("code", code);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    private static Keel.Runtime.Import.KeelImportException TooMany(KeelCall call)
    {
        call.Http.Response.Headers.RetryAfter = "5";
        return new Keel.Runtime.Import.KeelImportException(429, MessageCodes.BulkConcurrent) { RetryAfterSeconds = 5 };
    }
}
