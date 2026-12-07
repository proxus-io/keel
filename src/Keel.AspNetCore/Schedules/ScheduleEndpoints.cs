using System.Text.Json;
using Keel.AspNetCore.Http;
using Keel.Data.Postgres.BusinessTime;
using Keel.Data.Postgres.Schedules;
using Keel.Data.Postgres.Users;
using Keel.Runtime;
using Keel.Runtime.I18n;
using Keel.Runtime.Schedules;
using Keel.Runtime.Time;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Keel.AspNetCore.Schedules;

/// <summary>
/// <c>/api/schedules</c> (404 unless <see cref="KeelRuntime.SchedulesActive"/>; every operation is refused under view-as):
/// <c>GET schedules/info</c>; <c>GET schedules?scope=mine|tenant</c> (tenant: administrators); <c>POST schedules</c>;
/// <c>GET|PUT|DELETE schedules/{id}</c> (<c>If-Match</c>; PUT by the owner only, DELETE also by administrators);
/// <c>POST schedules/{id}/run|pause|resume</c> (owner or administrator; a run always executes as the owner); <c>POST schedules/next-runs</c>.
/// A user may schedule what they can read: the source is probed with the caller's permissions when it is saved, and re-checked with the
/// owner's (and each recipient's) current permissions at every run. Creating needs <c>Keel.$schedules</c> (<see cref="KeelScheduleOptions.RequireCapability"/>).
/// </summary>
internal static class ScheduleEndpoints
{
    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/schedules/info", KeelHandler.Wrap("schedules.info", InfoAsync));
        api.MapGet("/schedules", KeelHandler.Wrap("schedules", ListAsync));
        api.MapPost("/schedules", KeelHandler.Wrap("schedule.create", CreateAsync));
        api.MapPost("/schedules/next-runs", KeelHandler.Wrap("schedules.nextRuns", NextRunsAsync));
        api.MapGet("/schedules/{id}", KeelHandler.Wrap("schedule.get", GetAsync));
        api.MapPut("/schedules/{id}", KeelHandler.Wrap("schedule.update", UpdateAsync));
        api.MapDelete("/schedules/{id}", KeelHandler.Wrap("schedule.delete", DeleteAsync));
        api.MapPost("/schedules/{id}/run", KeelHandler.Wrap("schedule.run", RunAsync));
        api.MapPost("/schedules/{id}/pause", KeelHandler.Wrap("schedule.pause", c => SetEnabledAsync(c, false)));
        api.MapPost("/schedules/{id}/resume", KeelHandler.Wrap("schedule.resume", c => SetEnabledAsync(c, true)));
        NotificationEndpoints.Map(api);
    }

    private static void RequireActive(KeelCall call)
    {
        if (!call.Runtime.SchedulesActive) throw new KeelNotFoundException();
        if (call.ViewAs is not null) throw new KeelForbiddenException("Viewing as another role is read-only.") { Code = MessageCodes.ViewAsReadOnly };
    }

    private static bool IsAdmin(KeelCall call) => call.Permissions.IsAdministrative;

    private static bool CanCreate(KeelCall call) => call.Permissions.CanSchedule(call.Runtime.Options.Schedules.RequireCapability);

    private static KeelForbiddenException Forbidden(KeelCall call) =>
        new(call.Text.Message(ScheduleMessageCodes.Forbidden, ScheduleMessageCodes.English[ScheduleMessageCodes.Forbidden])) { Code = ScheduleMessageCodes.Forbidden };

    public static async Task InfoAsync(KeelCall call)
    {
        RequireActive(call);
        var zone = (await call.Runtime.UserAnchorAsync(call.Context.TenantId, call.Context.UserId, call.Aborted)).ZoneId;
        var calendars = await new PgWorkCalendarStore(call.Runtime.Postgres.DataSource).ListAsync(call.Context, ct: call.Aborted);
        await using var response = new JsonResponse();
        var w = response.Writer;
        w.WriteStartObject();
        w.WriteBoolean("canCreate", CanCreate(call));
        w.WriteBoolean("canAdmin", IsAdmin(call));
        w.WriteBoolean("mail", MailActive(call));
        w.WriteString("timeZone", zone);
        w.WriteNumber("maxRecipients", call.Runtime.Options.Schedules.MaxRecipients);
        w.WriteStartArray("calendars");
        foreach (var c in calendars) w.WriteStringValue(c.Name);
        w.WriteEndArray();
        w.WriteEndObject();
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    internal static bool MailActive(KeelCall call) =>
        call.Runtime.Journal.Routes.Of(MailHandler.Topic).Count > 0 && call.Http.RequestServices.GetService<IKeelMailSender>() is { IsEnabled: true };

    public static async Task ListAsync(KeelCall call)
    {
        RequireActive(call);
        var all = call.Http.Request.Query["scope"].ToString() switch
        {
            "" or "mine" => false,
            "tenant" => IsAdmin(call) ? true : throw new KeelForbiddenException("Only administrators see the organization's schedules."),
            _ => throw new KeelQueryException("'scope' must be 'mine' or 'tenant'.") { Field = "scope" },
        };
        var items = await call.Runtime.ScheduleStore.ListAsync(call.Context, all, call.Aborted);
        await using var response = new JsonResponse();
        var w = response.Writer;
        w.WriteStartObject();
        w.WriteStartArray("items");
        foreach (var s in items) Write(w, call, s);
        w.WriteEndArray();
        w.WriteEndObject();
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    public static async Task GetAsync(KeelCall call)
    {
        RequireActive(call);
        await SendAsync(call, await LoadAsync(call, IsAdmin(call)), StatusCodes.Status200OK);
    }

    public static async Task CreateAsync(KeelCall call)
    {
        RequireActive(call);
        if (!CanCreate(call)) throw Forbidden(call);
        var input = await ReadAsync(call);
        var options = call.Runtime.Options.Schedules;
        if (await call.Runtime.ScheduleStore.CountOwnAsync(call.Context, call.Aborted) >= options.MaxPerUser)
            throw new KeelQueryException(call.Text.Message(ScheduleMessageCodes.TooMany, ScheduleMessageCodes.English[ScheduleMessageCodes.TooMany],
                ("max", options.MaxPerUser.ToString(System.Globalization.CultureInfo.InvariantCulture)))) { Code = ScheduleMessageCodes.TooMany };
        var next = input.Enabled ? await call.Runtime.NextRunAsync(call.Context.TenantId, call.Context.UserId, input.Recurrence, call.Context.Now, call.Aborted) : null;
        Guid id;
        await using (var session = call.OpenSession())
        {
            id = await PgScheduleStore.CreateAsync(session, input, next, call.Aborted);
            await session.CommitAsync(call.Aborted);
        }
        call.Http.Response.Headers.Location = $"{call.Http.Request.PathBase}/api/schedules/{id:D}";
        await SendAsync(call, await LoadAsync(call, false, id), StatusCodes.Status201Created);
    }

    public static async Task UpdateAsync(KeelCall call)
    {
        RequireActive(call);
        if (!CanCreate(call)) throw Forbidden(call);
        var id = call.ObjectId();
        var expected = call.IfMatchVersion();
        _ = await LoadAsync(call, false, id);
        var input = await ReadAsync(call);
        var next = input.Enabled ? await call.Runtime.NextRunAsync(call.Context.TenantId, call.Context.UserId, input.Recurrence, call.Context.Now, call.Aborted) : null;
        await using (var session = call.OpenSession())
        {
            await PgScheduleStore.UpdateAsync(session, id, input, next, expected, call.Aborted);
            await session.CommitAsync(call.Aborted);
        }
        await SendAsync(call, await LoadAsync(call, false, id), StatusCodes.Status200OK);
    }

    public static async Task DeleteAsync(KeelCall call)
    {
        RequireActive(call);
        var id = call.ObjectId();
        var expected = call.IfMatchVersion();
        var s = await LoadAsync(call, IsAdmin(call), id);
        await using (var session = call.OpenSession())
        {
            await PgScheduleStore.DeleteAsync(session, id, expected, s.OwnerId != call.Context.UserId, call.Aborted);
            await session.CommitAsync(call.Aborted);
        }
        call.Http.Response.StatusCode = StatusCodes.Status204NoContent;
    }

    public static async Task SetEnabledAsync(KeelCall call, bool enabled)
    {
        RequireActive(call);
        var s = await LoadAsync(call, IsAdmin(call));
        if (enabled && s.OwnerId == call.Context.UserId && !CanCreate(call)) throw Forbidden(call);
        var next = enabled ? await call.Runtime.NextRunAsync(s.TenantId, s.OwnerId, s.Recurrence, call.Context.Now, call.Aborted) : null;
        await using (var session = call.OpenSession())
        {
            await PgScheduleStore.SetEnabledAsync(session, s.Id, enabled, next, s.OwnerId != call.Context.UserId, call.Aborted);
            await session.CommitAsync(call.Aborted);
        }
        await SendAsync(call, await LoadAsync(call, IsAdmin(call), s.Id), StatusCodes.Status200OK);
    }

    /// <summary>Runs the schedule now, as its OWNER (with the owner's current permissions), and records the outcome like a scheduled run.</summary>
    public static async Task RunAsync(KeelCall call)
    {
        RequireActive(call);
        var s = await LoadAsync(call, IsAdmin(call));
        if (s.OwnerId == call.Context.UserId && !CanCreate(call)) throw Forbidden(call);
        var result = await call.Http.RequestServices.GetRequiredService<ScheduleWorker>().RunAndRecordAsync(s, call.Aborted);
        await using var response = new JsonResponse();
        var w = response.Writer;
        w.WriteStartObject();
        w.WriteString("status", StoredSchedule.StatusName(result.Status));
        if (result.Message is null) w.WriteNull("message"); else w.WriteString("message", result.Message);
        w.WriteNumber("notifications", result.Notifications);
        w.WriteEndObject();
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    /// <summary>The next five occurrences of a recurrence (the dialog's preview), in its zone or the caller's anchor zone.</summary>
    public static async Task NextRunsAsync(KeelCall call)
    {
        RequireActive(call);
        Recurrence recurrence;
        using (var body = await call.ReadBodyAsync()) recurrence = ScheduleJson.ParseRecurrenceBody(body.WrittenSpan);
        var zone = recurrence.TimeZone ?? (await call.Runtime.UserAnchorAsync(call.Context.TenantId, call.Context.UserId, call.Aborted)).ZoneId;
        var runs = new List<DateTimeOffset>();
        var at = call.Context.Now;
        for (var i = 0; i < 5 && await call.Runtime.NextRunAsync(call.Context.TenantId, call.Context.UserId, recurrence with { TimeZone = zone }, at, call.Aborted) is { } next; i++)
        {
            runs.Add(next);
            at = next;
        }
        await using var response = new JsonResponse();
        var w = response.Writer;
        w.WriteStartObject();
        w.WriteString("timeZone", zone);
        w.WriteStartArray("runs");
        foreach (var r in runs) w.WriteStringValue(r.UtcDateTime);
        w.WriteEndArray();
        w.WriteEndObject();
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    /// <summary>Parses the body, fills the zone (the caller's anchor zone), checks recipients and probes the source as the caller.</summary>
    private static async Task<ScheduleInput> ReadAsync(KeelCall call)
    {
        ScheduleInput input;
        using (var body = await call.ReadBodyAsync()) input = ScheduleJson.ParseInput(body.WrittenSpan, call.Runtime.Options.Schedules.MaxRecipients);
        if (input.Kind == ScheduleKind.Subscription && input.Recipients.Count > 0)
            throw new KeelQueryException("Subscriptions notify their owner only.") { Field = "recipients" };
        if (input.Recurrence.Kind != RecurrenceKind.Interval && input.Recurrence.TimeZone is null)
            input = input with { Recurrence = input.Recurrence with { TimeZone = (await call.Runtime.UserAnchorAsync(call.Context.TenantId, call.Context.UserId, call.Aborted)).ZoneId } };
        if (input.Recurrence.UsesCalendar && input.Recurrence.Calendar is { } calendar
            && await new PgWorkCalendarStore(call.Runtime.Postgres.DataSource).FindAsync(call.Context, calendar, call.Aborted) is null)
            throw new KeelQueryException("Unknown work calendar.") { Field = "recurrence.calendar" };
        var users = new PgUserStore(call.Runtime.Postgres.DataSource);
        foreach (var r in input.Recipients.Where(r => r != call.Context.UserId))
            if (await users.GetAsync(call.Context, r, call.Aborted) is not { Active: true })
                throw new KeelQueryException("Unknown or inactive recipient.") { Field = "recipients" };
        if (await new ScheduleSources(call.Runtime, call.Http.RequestServices).ProbeAsync(input, call, call.Aborted) is { } problem)
            throw new KeelQueryException(problem) { Field = "source", Code = ScheduleMessageCodes.SourceUnavailable };
        return input with { Recipients = [.. input.Recipients.Where(r => r != call.Context.UserId)] };
    }

    private static async Task<StoredSchedule> LoadAsync(KeelCall call, bool all, Guid? id = null) =>
        await call.Runtime.ScheduleStore.GetAsync(call.Context, id ?? call.ObjectId(), all, call.Aborted) ?? throw new KeelNotFoundException();

    private static async Task SendAsync(KeelCall call, StoredSchedule s, int status)
    {
        await using var response = new JsonResponse();
        Write(response.Writer, call, s);
        call.Http.Response.Headers.ETag = $"\"{s.Version}\"";
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http, status);
    }

    internal static void Write(Utf8JsonWriter w, KeelCall call, StoredSchedule s)
    {
        w.WriteStartObject();
        w.WriteString("id", s.Id);
        w.WriteNumber("version", s.Version);
        w.WriteString("kind", s.Kind == ScheduleKind.Report ? "report" : "subscription");
        w.WriteString("name", s.Name);
        w.WriteString("ownerId", s.OwnerId);
        w.WriteString("ownerName", s.OwnerName);
        w.WriteBoolean("enabled", s.Enabled);
        if (s.PausedReason is null) w.WriteNull("pausedReason"); else w.WriteString("pausedReason", s.PausedReason);
        w.WritePropertyName("source");
        ScheduleJson.WriteSource(w, s.Source);
        w.WriteString("format", s.Format);
        w.WritePropertyName("recurrence");
        ScheduleJson.WriteRecurrence(w, s.Recurrence);
        w.WriteStartArray("recipients");
        foreach (var r in s.Recipients) w.WriteStringValue(r);
        w.WriteEndArray();
        w.WriteBoolean("email", s.Email);
        Time(w, "nextRunAt", s.Enabled ? s.NextRunAt : null);
        Time(w, "lastRunAt", s.LastRunAt);
        if (s.LastStatus is { } status) w.WriteString("lastStatus", StoredSchedule.StatusName(status)); else w.WriteNull("lastStatus");
        if (s.LastMessage is null) w.WriteNull("lastMessage"); else w.WriteString("lastMessage", s.LastMessage);
        Time(w, "createdAt", s.CreatedAt);
        Time(w, "updatedAt", s.UpdatedAt);
        w.WriteBoolean("canEdit", s.OwnerId == call.Context.UserId);
        w.WriteEndObject();
    }

    private static void Time(Utf8JsonWriter w, string name, DateTimeOffset? value)
    {
        if (value is { } v) w.WriteString(name, v.UtcDateTime); else w.WriteNull(name);
    }
}
