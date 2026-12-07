using System.Globalization;
using Keel.AspNetCore.Http;
using Keel.Data.Postgres;
using Keel.Data.Postgres.Alarms;
using Keel.Metadata;
using Keel.Runtime;
using Keel.Runtime.Alarms;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Keel.Runtime.I18n;

namespace Keel.AspNetCore.Alarms;

/// <summary>
/// The alarm API (only while <see cref="KeelRuntime.AlarmsActive"/>; 404 otherwise). Every response is limited to the caller's visible
/// alarms (<see cref="AlarmVisibility"/>); single alarms the caller may not see answer 404 like unknown ones. Commands need
/// <see cref="AlarmSecurity.CanHandle"/> (403 <c>keel.forbidden.alarms</c>) and are refused under view-as.
/// <list type="bullet">
/// <item><c>GET alarms?state=open|active,acknowledged,cleared,closed&amp;severity=&amp;rule=&amp;scopeEntity=&amp;scope=&amp;shelved=&amp;take=&amp;cursor=</c>:
/// most recently raised first, keyset paged (<c>{"items":[…],"next":"…"|null}</c>).</item>
/// <item><c>GET alarms/summary</c>: counts of the open alarms (active, unacknowledged, critical, unread since <c>POST alarms/seen</c>) and the
/// newest ones for the notification center.</item>
/// <item><c>GET alarms/{id}</c>: the alarm with its timeline. <c>POST alarms/{id}/ack|shelve|unshelve|comment</c> with
/// <c>{"comment"?,"minutes"?}</c> (shelve needs minutes, comment needs a comment).</item>
/// </list>
/// </summary>
internal static class AlarmEndpoints
{
    public const int DefaultTake = 50, SummaryItems = 10, SummaryScan = 5000;

    public static void Map(IEndpointRouteBuilder api)
    {
        api.MapGet("/alarms", KeelHandler.Wrap("alarms", ListAsync));
        api.MapGet("/alarms/summary", KeelHandler.Wrap("alarms.summary", SummaryAsync));
        api.MapPost("/alarms/seen", KeelHandler.Wrap("alarms.seen", SeenAsync));
        api.MapGet("/alarms/{id}", KeelHandler.Wrap("alarm.get", GetAsync));
        api.MapPost("/alarms/{id}/ack", KeelHandler.Wrap("alarm.ack", c => CommandAsync(c, "ack")));
        api.MapPost("/alarms/{id}/shelve", KeelHandler.Wrap("alarm.shelve", c => CommandAsync(c, "shelve")));
        api.MapPost("/alarms/{id}/unshelve", KeelHandler.Wrap("alarm.unshelve", c => CommandAsync(c, "unshelve")));
        api.MapPost("/alarms/{id}/comment", KeelHandler.Wrap("alarm.comment", c => CommandAsync(c, "comment")));
    }

    private static void RequireActive(KeelCall call)
    {
        if (!call.Runtime.AlarmsActive) throw new KeelNotFoundException();
    }

    public static async Task ListAsync(KeelCall call)
    {
        RequireActive(call);
        var view = new AlarmVisibility(call);
        var q = call.Http.Request.Query;
        var rules = view.Rules.Values.Select(r => r.Rule).ToList();
        if (q["rule"] is { Count: > 0 } ruleFilter)
        {
            var wanted = Split(ruleFilter.ToString());
            rules = [.. rules.Where(r => wanted.Contains(r.Id))];
        }
        string? scopeEntity = q["scopeEntity"] is { Count: > 0 } se ? se.ToString() : null;
        if (scopeEntity is not null) rules = [.. rules.Where(r => string.Equals(r.ScopeEntityId, scopeEntity, StringComparison.Ordinal))];
        Guid? scope = null;
        if (q["scope"] is { Count: > 0 } s)
            scope = Guid.TryParse(s.ToString(), CultureInfo.InvariantCulture, out var g) ? g : throw new KeelQueryException("Invalid 'scope'.") { Field = "scope" };
        var take = DefaultTake;
        if (q["take"] is { Count: > 0 } t
            && (!int.TryParse(t.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out take) || take is < 1 or > PgAlarmStore.MaxTake))
            throw new KeelQueryException($"'take' must be 1..{PgAlarmStore.MaxTake}.") { Field = "take" };
        (DateTimeOffset, Guid)? after = null;
        if (q["cursor"] is { Count: > 0 } c)
        {
            if (!AlarmVisibility.TryParseCursor(c.ToString(), out var cursor)) throw new KeelQueryException("Invalid 'cursor'.") { Field = "cursor" };
            after = cursor;
        }
        bool? shelved = q["shelved"] is { Count: > 0 } sh
            ? bool.TryParse(sh.ToString(), out var b) ? b : throw new KeelQueryException("'shelved' must be true or false.") { Field = "shelved" }
            : null;
        var query = new AlarmQuery
        {
            RuleIds = [.. rules.Select(r => r.Id)],
            States = q["state"] is { Count: > 0 } st ? States(st.ToString()) : null,
            Severities = q["severity"] is { Count: > 0 } sv ? [.. Split(sv.ToString()).Select(x => AlarmNames.ParseSeverity(x) ?? throw Invalid("severity", x))] : null,
            ScopeEntityId = scopeEntity,
            ScopeId = scope,
            Shelved = shelved,
            Now = call.Context.Now,
            After = after,
            Take = take + 1,
        };
        // Filter-and-refill: rows the caller may not see are dropped, further pages are read until the page is full (bounded).
        var items = new List<AlarmInstance>();
        var exhausted = false;
        for (var round = 0; round < 10 && items.Count <= take && !exhausted; round++)
        {
            var page = await call.Runtime.AlarmStore.ListAsync(call.Context, query, call.Aborted);
            exhausted = page.Count < query.Take;
            if (page.Count > 0) query = query with { After = (page[^1].LastRaisedAt, page[^1].Id) };
            items.AddRange(await view.FilterAsync(page, static a => (a.RuleId, a.ScopeId)));
        }
        var more = items.Count > take;
        if (more) items.RemoveRange(take, items.Count - take);
        await view.LoadZonesAsync(items);
        await using var response = new JsonResponse();
        var w = response.Writer;
        w.WriteStartObject();
        w.WriteStartArray("items");
        foreach (var a in items) view.Write(w, a, view.Rules[a.RuleId].Rule, call.Context.Now);
        w.WriteEndArray();
        if (more || (!exhausted && items.Count > 0)) w.WriteString("next", AlarmVisibility.Cursor(items[^1]));
        else w.WriteNull("next");
        w.WriteEndObject();
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    public static async Task SummaryAsync(KeelCall call)
    {
        RequireActive(call);
        var view = new AlarmVisibility(call);
        var store = call.Runtime.AlarmStore;
        var open = await store.OpenAsync(call.Context, [.. view.Rules.Keys], SummaryScan, call.Aborted);
        var visible = await view.FilterAsync(open, static r => (r.RuleId, r.ScopeId));
        var now = call.Context.Now;
        var seen = await store.SeenAsync(call.Context, call.Aborted);
        var unshelved = visible.Where(r => r.ShelvedUntil is not { } until || until <= now).ToList();
        await view.LoadZonesAsync(unshelved.Take(SummaryItems).Select(r => (r.RuleId, r.ScopeId)));
        await using var response = new JsonResponse();
        var w = response.Writer;
        w.WriteStartObject();
        w.WriteNumber("open", unshelved.Count);
        w.WriteNumber("active", unshelved.Count(r => r.State is AlarmState.Active or AlarmState.Acknowledged));
        w.WriteNumber("unacknowledged", unshelved.Count(r => r.State is AlarmState.Active or AlarmState.Cleared));
        w.WriteNumber("critical", unshelved.Count(r => r.Severity == AlarmSeverity.Critical && r.State != AlarmState.Acknowledged));
        w.WriteNumber("unread", unshelved.Count(r => seen is null || r.LastRaisedAt > seen));
        w.WriteNumber("shelved", visible.Count - unshelved.Count);
        w.WriteBoolean("truncated", open.Count >= SummaryScan);
        w.WriteBoolean("canHandle", view.CanHandleAny);
        AlarmVisibility.Time(w, "seenAt", seen);
        w.WriteStartArray("items");
        foreach (var row in unshelved.Take(SummaryItems))
            if (await store.GetAsync(call.Context, row.Id, call.Aborted) is { } alarm) view.Write(w, alarm, view.Rules[alarm.RuleId].Rule, now);
        w.WriteEndArray();
        w.WriteEndObject();
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    public static async Task SeenAsync(KeelCall call)
    {
        RequireActive(call);
        await call.Runtime.AlarmStore.MarkSeenAsync(call.Context, call.Context.Now, call.Aborted);
        call.Http.Response.StatusCode = StatusCodes.Status204NoContent;
    }

    public static async Task GetAsync(KeelCall call)
    {
        RequireActive(call);
        var view = new AlarmVisibility(call);
        var (alarm, rule) = await view.RequireAsync(AlarmId(call));
        var events = await call.Runtime.AlarmStore.EventsAsync(call.Context, alarm.Id, call.Aborted);
        await view.LoadZonesAsync([alarm]);
        await using var response = new JsonResponse();
        WriteDetail(response.Writer, view, alarm, rule, events, call.Context.Now);
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    private static async Task CommandAsync(KeelCall call, string command)
    {
        RequireActive(call);
        var view = new AlarmVisibility(call);
        var (alarm, rule) = await view.RequireAsync(AlarmId(call));
        if (!view.CanHandle(rule)) throw new KeelForbiddenException(MessageCodes.Template(AlarmMessageCodes.Forbidden)) { Code = AlarmMessageCodes.Forbidden };
        AlarmCommand body;
        using (var raw = await RequestBody.ReadJsonAsync(call.Http, AlarmJson.MaxBodyBytes))
            body = AlarmJson.Parse(raw.WrittenSpan, command == "comment", command == "shelve", call.Runtime.Options.Alarms.MaxShelveMinutes);
        await using var session = call.OpenSession();
        var result = command switch
        {
            "ack" => await PgAlarmStore.AcknowledgeAsync(session, alarm.Id, body.Comment, call.Aborted),
            "shelve" => await PgAlarmStore.ShelveAsync(session, alarm.Id, session.Now.AddMinutes(body.Minutes!.Value), body.Comment, call.Aborted),
            "unshelve" => await PgAlarmStore.UnshelveAsync(session, alarm.Id, body.Comment, call.Aborted),
            _ => await PgAlarmStore.CommentAsync(session, alarm.Id, body.Comment!, call.Aborted),
        };
        await call.Runtime.NotifyAlarmsAsync(session, result.Changes, call.Aborted);
        await session.CommitAsync(call.Aborted);
        call.Runtime.PublishAlarmsAfterCommit(result.Changes);
        var events = await call.Runtime.AlarmStore.EventsAsync(call.Context, alarm.Id, call.Aborted);
        await view.LoadZonesAsync([result.Alarm]);
        await using var response = new JsonResponse();
        WriteDetail(response.Writer, view, result.Alarm, rule, events, call.Context.Now);
        DataEndpoints.NoStore(call.Http);
        await response.SendAsync(call.Http);
    }

    private static void WriteDetail(System.Text.Json.Utf8JsonWriter w, AlarmVisibility view, AlarmInstance alarm, AlarmRuleDescriptor rule,
        List<AlarmEventRecord> events, DateTimeOffset now)
    {
        w.WriteStartObject();
        w.WritePropertyName("alarm");
        view.Write(w, alarm, rule, now);
        w.WriteStartArray("events");
        foreach (var e in events)
        {
            w.WriteStartObject();
            w.WriteString("id", e.Id);
            AlarmVisibility.Time(w, "at", e.At);
            w.WriteString("kind", AlarmNames.Event(e.Kind));
            if (e.UserName is null) w.WriteNull("user"); else w.WriteString("user", e.UserName);
            if (e.Comment is null) w.WriteNull("comment"); else w.WriteString("comment", e.Comment);
            if (rule.IsTelemetry && e.Value is { } v && double.IsFinite(v)) w.WriteNumber("value", v); else w.WriteNull("value");
            AlarmVisibility.Time(w, "shelvedUntil", e.ShelvedUntil);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }

    private static Guid AlarmId(KeelCall call) =>
        call.Http.GetRouteValue("id") is string s && Guid.TryParse(s, CultureInfo.InvariantCulture, out var id) ? id : throw new KeelNotFoundException();

    private static HashSet<string> Split(string text) =>
        [.. text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    private static List<AlarmState> States(string text)
    {
        var result = new List<AlarmState>();
        foreach (var s in Split(text))
        {
            if (s == "open") result.AddRange([AlarmState.Active, AlarmState.Acknowledged, AlarmState.Cleared]);
            else result.Add(AlarmNames.ParseState(s) ?? throw Invalid("state", s));
        }
        return result;
    }

    private static KeelQueryException Invalid(string field, string value) =>
        new($"Unknown {field} '{(value.Length > 40 ? value[..40] : value)}'.") { Field = field };
}
