using System.Globalization;
using System.Text.Json;
using Keel.AspNetCore.Http;
using Keel.Data.Postgres.Schedules;
using Keel.Runtime;
using Keel.Runtime.I18n;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Keel.AspNetCore.Schedules;

/// <summary>
/// The caller's notification center (404 unless schedules are active; refused under view-as): <c>GET notifications?take=&amp;cursor=&amp;unread=</c>
/// (newest first, keyset paged, with the unread count), <c>POST notifications/read</c> (<c>{"ids":[..]}</c> or <c>{"all":true}</c>) and
/// <c>DELETE notifications/{id}</c>. Report files are downloaded through <c>GET /api/files/{fileId}</c> (the recipient's own pending file).
/// </summary>
internal static class NotificationEndpoints
{
    public const int DefaultTake = 30;

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/notifications", KeelHandler.Wrap("notifications", ListAsync));
        api.MapPost("/notifications/read", KeelHandler.Wrap("notifications.read", ReadAsync));
        api.MapDelete("/notifications/{id}", KeelHandler.Wrap("notification.delete", DeleteAsync));
    }

    private static PgNotificationStore Store(KeelCall call)
    {
        if (!call.Runtime.SchedulesActive) throw new KeelNotFoundException();
        if (call.ViewAs is not null) throw new KeelForbiddenException("Viewing as another role is read-only.") { Code = MessageCodes.ViewAsReadOnly };
        return new PgNotificationStore(call.Runtime.Postgres.DataSource);
    }

    public static async Task ListAsync(KeelCall call)
    {
        var store = Store(call);
        var q = call.Http.Request.Query;
        var take = DefaultTake;
        if (q["take"] is { Count: > 0 } t && (!int.TryParse(t.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out take)
            || take is < 1 or > PgNotificationStore.MaxTake))
            throw new KeelQueryException($"'take' must be 1..{PgNotificationStore.MaxTake}.") { Field = "take" };
        (DateTimeOffset, Guid)? before = null;
        if (q["cursor"] is { Count: > 0 } c)
        {
            var parts = c.ToString().Split('_');
            if (parts.Length != 2 || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
                || !Guid.TryParse(parts[1], out var cid) || ticks > DateTimeOffset.MaxValue.UtcTicks)
                throw new KeelQueryException("Invalid 'cursor'.") { Field = "cursor" };
            before = (new DateTimeOffset(ticks, TimeSpan.Zero), cid);
        }
        var unreadOnly = q["unread"].ToString() == "true";
        var (items, unread) = await store.ListAsync(call.Context, take + 1, before, unreadOnly, call.Runtime.Options.Schedules.NotificationRetention, call.Aborted);
        var more = items.Count > take;
        if (more) items.RemoveRange(take, items.Count - take);
        await using var response = new JsonResponse();
        var w = response.Writer;
        w.WriteStartObject();
        w.WriteStartArray("items");
        foreach (var n in items) Write(w, n);
        w.WriteEndArray();
        w.WriteNumber("unread", unread);
        if (more) w.WriteString("next", items[^1].CreatedAt.UtcTicks.ToString(CultureInfo.InvariantCulture) + "_" + items[^1].Id.ToString("N"));
        else w.WriteNull("next");
        w.WriteEndObject();
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    public static async Task ReadAsync(KeelCall call)
    {
        var store = Store(call);
        List<Guid>? ids = null;
        using (var body = await call.ReadBodyAsync())
        {
            using var doc = JsonDocument.Parse(body.WrittenMemory);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new KeelQueryException("Expected an object.");
            var all = root.TryGetProperty("all", out var a) && a.ValueKind == JsonValueKind.True;
            if (!all)
            {
                if (!root.TryGetProperty("ids", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > PgNotificationStore.MaxTake)
                    throw new KeelQueryException($"Send 'ids' (at most {PgNotificationStore.MaxTake}) or \"all\": true.") { Field = "ids" };
                ids = [];
                foreach (var e in list.EnumerateArray())
                    if (e.ValueKind == JsonValueKind.String && e.TryGetGuid(out var g)) ids.Add(g);
                    else throw new KeelQueryException("Invalid id.") { Field = "ids" };
            }
        }
        await store.MarkReadAsync(call.Context, ids, call.Aborted);
        call.Http.Response.StatusCode = StatusCodes.Status204NoContent;
    }

    public static async Task DeleteAsync(KeelCall call)
    {
        var store = Store(call);
        if (!await store.DeleteAsync(call.Context, call.ObjectId(), call.Aborted)) throw new KeelNotFoundException();
        call.Http.Response.StatusCode = StatusCodes.Status204NoContent;
    }

    private static void Write(Utf8JsonWriter w, NotificationEntry n)
    {
        w.WriteStartObject();
        w.WriteString("id", n.Id);
        w.WriteString("kind", n.Kind);
        w.WriteString("title", n.Title);
        w.WriteString("body", n.Body);
        w.WriteString("createdAt", n.CreatedAt.UtcDateTime);
        if (n.ReadAt is { } read) w.WriteString("readAt", read.UtcDateTime); else w.WriteNull("readAt");
        if (n.ScheduleId is { } sid) w.WriteString("scheduleId", sid); else w.WriteNull("scheduleId");
        if (n.File is { } f)
        {
            w.WriteStartObject("file");
            w.WriteString("id", f.Id);
            w.WriteString("fileName", f.FileName);
            w.WriteNumber("size", f.Size);
            w.WriteString("contentType", f.ContentType);
            w.WriteString("expiresAt", f.ExpiresAt.UtcDateTime);
            w.WriteEndObject();
        }
        else w.WriteNull("file");
        if (n.LinkEntity is { } entity && n.LinkId is { } id)
        {
            w.WriteStartObject("link");
            w.WriteString("entity", entity);
            w.WriteString("id", id);
            w.WriteEndObject();
        }
        else w.WriteNull("link");
        w.WriteEndObject();
    }
}
