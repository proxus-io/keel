using System.Globalization;
using System.Text;
using System.Text.Json;
using Keel.Data.Postgres.BusinessTime;
using Keel.Runtime;
using Keel.Runtime.Time;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Keel.AspNetCore.Http;

/// <summary>
/// Work calendars of the tenant (<c>keel.work_calendar</c>): <c>GET /api/calendars</c> (<c>{"items":[..],"canManage"}</c>), <c>GET
/// /api/calendars/{name}</c>, and for callers who may edit organization settings <c>POST /api/calendars</c>
/// <c>{"name","caption","definition"}</c> (201), <c>PUT /api/calendars/{id}</c> <c>{"caption","definition"}</c> and <c>DELETE
/// /api/calendars/{id}</c> with <c>If-Match</c> (409 when stale). Writes are audited (<c>Keel.WorkCalendar</c>) and refresh business time
/// on this node at once. Every user may read calendars (they hold no object data).
/// </summary>
internal static class CalendarEndpoints
{
    public const int MaxCalendars = 200;

    public static void Map(Microsoft.AspNetCore.Routing.RouteGroupBuilder api)
    {
        api.MapGet("/calendars", KeelHandler.Wrap("calendars", ListAsync));
        api.MapGet("/calendars/{name}", KeelHandler.Wrap("calendar.get", GetAsync));
        api.MapPost("/calendars", KeelHandler.Wrap("calendar.create", CreateAsync));
        api.MapPut("/calendars/{id}", KeelHandler.Wrap("calendar.update", UpdateAsync));
        api.MapDelete("/calendars/{id}", KeelHandler.Wrap("calendar.delete", DeleteAsync));
    }

    private static PgWorkCalendarStore Store(KeelCall call) => new(call.Runtime.Postgres.DataSource);

    private static bool CanManage(KeelCall call) => call.ViewAs is null && call.Permissions.CanEditTenantSettings;

    public static async Task ListAsync(KeelCall call)
    {
        var items = await Store(call).ListAsync(call.Context, MaxCalendars, call.Aborted);
        await using var response = new JsonResponse();
        var w = response.Writer;
        w.WriteStartObject();
        w.WriteStartArray("items");
        foreach (var c in items) Write(w, c);
        w.WriteEndArray();
        w.WriteBoolean("canManage", CanManage(call));
        w.WriteEndObject();
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    public static async Task GetAsync(KeelCall call)
    {
        var name = call.Http.Request.RouteValues["name"] as string;
        if (!WorkCalendar.IsValidName(name)) throw new KeelNotFoundException();
        var c = await Store(call).FindAsync(call.Context, name!, call.Aborted) ?? throw new KeelNotFoundException();
        await SendAsync(call, c, StatusCodes.Status200OK);
    }

    public static async Task CreateAsync(KeelCall call)
    {
        RequireManage(call);
        var (name, caption, definition) = await ReadAsync(call, create: true);
        if ((await Store(call).ListAsync(call.Context, MaxCalendars, call.Aborted)).Count >= MaxCalendars)
            throw new KeelQueryException($"At most {MaxCalendars} work calendars.");
        (Guid Id, long Version) created;
        await using (var session = call.OpenSession())
        {
            created = await PgWorkCalendarStore.CreateAsync(session, name!, caption, definition, call.Aborted);
            await session.CommitAsync(call.Aborted);
        }
        call.Runtime.InvalidateBusinessTime(call.Context.TenantId);
        var stored = await Store(call).FindAsync(call.Context, name!, call.Aborted) ?? throw new KeelNotFoundException();
        call.Http.Response.Headers.Location = $"{call.Http.Request.PathBase}{call.Http.Request.Path}/{Uri.EscapeDataString(name!)}";
        await SendAsync(call, stored, StatusCodes.Status201Created);
    }

    public static async Task UpdateAsync(KeelCall call)
    {
        RequireManage(call);
        var id = call.ObjectId();
        var expected = call.IfMatchVersion();
        var current = (await Store(call).ListAsync(call.Context, MaxCalendars, call.Aborted)).FirstOrDefault(c => c.Id == id)
            ?? throw new KeelNotFoundException();
        var (name, caption, definition) = await ReadAsync(call, create: false);
        if (name is not null && name != current.Name) throw new KeelValidationException("name", "The name of a work calendar cannot be changed.");
        await using (var session = call.OpenSession())
        {
            await PgWorkCalendarStore.UpdateAsync(session, id, caption, definition, expected, call.Aborted);
            await session.CommitAsync(call.Aborted);
        }
        call.Runtime.InvalidateBusinessTime(call.Context.TenantId);
        var stored = await Store(call).FindAsync(call.Context, current.Name, call.Aborted) ?? throw new KeelNotFoundException();
        await SendAsync(call, stored, StatusCodes.Status200OK);
    }

    public static async Task DeleteAsync(KeelCall call)
    {
        RequireManage(call);
        var id = call.ObjectId();
        var expected = call.IfMatchVersion();
        await using (var session = call.OpenSession())
        {
            await PgWorkCalendarStore.DeleteAsync(session, id, expected, call.Aborted);
            await session.CommitAsync(call.Aborted);
        }
        call.Runtime.InvalidateBusinessTime(call.Context.TenantId);
        call.Http.Response.StatusCode = StatusCodes.Status204NoContent;
    }

    /// <summary><c>{"name"?,"caption","definition":{..}}</c>: the name (create only, validated), the caption (default: the name) and the
    /// canonical definition JSON (validated by <see cref="WorkCalendarJson"/>).</summary>
    private static async Task<(string? Name, string Caption, string Definition)> ReadAsync(KeelCall call, bool create)
    {
        using var buffer = await call.ReadBodyAsync();
        using var doc = JsonDocument.Parse(buffer.WrittenMemory, new JsonDocumentOptions { MaxDepth = 8 });
        if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new KeelQueryException("Expected an object.");
        string? name = null, caption = null;
        JsonElement? definition = null;
        foreach (var p in doc.RootElement.EnumerateObject())
        {
            switch (p.Name)
            {
                case "name": name = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : ""; break;
                case "caption": caption = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString()?.Trim() : ""; break;
                case "definition": definition = p.Value; break;
                case "id" or "version" or "updatedAt": break; // echoed by clients that send a whole item back
                default: throw new KeelQueryException($"Unknown property '{(p.Name.Length > 64 ? p.Name[..64] : p.Name)}'.");
            }
        }
        if (create && !WorkCalendar.IsValidName(name))
            throw new KeelValidationException("name", "A calendar name is 1-64 characters: a letter, then letters, digits, '_' or '-'.");
        caption = string.IsNullOrEmpty(caption) ? name ?? "" : caption;
        if (caption.Length is 0 or > WorkCalendar.MaxCaptionLength || caption.Any(char.IsControl))
            throw new KeelValidationException("caption", $"A caption is 1-{WorkCalendar.MaxCaptionLength} characters without control characters.");
        if (definition is not { ValueKind: JsonValueKind.Object } d) throw new KeelValidationException("definition", "A definition object is required.");
        var calendar = WorkCalendarJson.Parse(name ?? "x", Encoding.UTF8.GetBytes(d.GetRawText()));
        return (name, caption, WorkCalendarJson.ToJson(calendar));
    }

    private static void RequireManage(KeelCall call)
    {
        if (!CanManage(call)) throw new KeelForbiddenException("Managing work calendars needs the permission to edit organization settings.");
    }

    private static async Task SendAsync(KeelCall call, StoredWorkCalendar c, int status)
    {
        call.Http.Response.Headers.ETag = "\"" + c.Version.ToString(CultureInfo.InvariantCulture) + "\"";
        await using var response = new JsonResponse();
        Write(response.Writer, c);
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http, status);
    }

    internal static void Write(Utf8JsonWriter w, StoredWorkCalendar c)
    {
        w.WriteStartObject();
        w.WriteString("id", c.Id);
        w.WriteString("name", c.Name);
        w.WriteString("caption", c.Caption);
        w.WriteNumber("version", c.Version);
        w.WriteString("updatedAt", c.UpdatedAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture));
        w.WritePropertyName("definition");
        WorkCalendarJson.Write(w, c.Calendar);
        w.WriteEndObject();
    }
}
