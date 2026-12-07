using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Keel.Metadata;
using Keel.Runtime.I18n;
using Keel.Runtime.Schedules;
using Microsoft.AspNetCore.Http;

namespace Keel.AspNetCore.Schedules;

internal sealed partial class ScheduleSources
{
    /// <summary>
    /// Alarms visible to the reader from the source's minimum severity (and scope): a report lists the open ones (digest); a subscription
    /// the ones raised (again) after <paramref name="since"/>. Empty subscriptions produce no notification.
    /// </summary>
    public async Task<ReaderOutput> AlarmsAsync(StoredSchedule s, ScheduleReader reader, DateTimeOffset? since, CancellationToken ct)
    {
        var src = s.Source;
        var severity = src.MinSeverity switch { "critical" => "critical", "warning" => "warning,critical", _ => null };
        var query = new StringBuilder("?take=").Append(Math.Min(Options.MaxDigestItems + 1, 200).ToString(CultureInfo.InvariantCulture));
        if (since is null) query.Append("&state=open");
        if (severity is not null) query.Append("&severity=").Append(severity);
        if (src.ScopeEntity is not null) query.Append("&scopeEntity=").Append(Uri.EscapeDataString(src.ScopeEntity));
        if (src.Scope is { } scope) query.Append("&scope=").Append(scope.ToString("D"));
        var result = await CallAsync(reader, ScheduleInvoker.Alarms, "GET", "/api/alarms", [], query.ToString(), null, 4 * 1024 * 1024, ct);
        if (!result.IsSuccess) return Problem(result);
        var lines = new List<string>();
        (string, Guid)? link = null;
        using (var doc = JsonDocument.Parse(result.Body))
            foreach (var a in doc.RootElement.GetProperty("items").EnumerateArray())
            {
                var raised = a.GetProperty("lastRaisedAt").GetDateTimeOffset();
                if (since is { } after && raised <= after) continue;
                var scopeName = a.GetProperty("scopeName").ValueKind == JsonValueKind.String ? a.GetProperty("scopeName").GetString() : null;
                lines.Add($"[{a.GetProperty("severity").GetString()}] {a.GetProperty("caption").GetString()}" +
                    (scopeName is null ? "" : " – " + scopeName) + ": " + a.GetProperty("message").GetString() + " (" + reader.Format.DateTime(raised) + ")");
                link ??= (a.GetProperty("scopeEntity").GetString()!, a.GetProperty("scopeId").GetGuid());
            }
        if (lines.Count == 0) return new ReaderOutput(ScheduleRunStatus.Empty, "", "");
        var code = since is null ? ScheduleMessageCodes.AlarmDigestTitle : ScheduleMessageCodes.AlarmTitle;
        return Lines(reader, Title(reader, code, ("name", s.Name), ("count", Count(reader, lines.Count))), lines, lines.Count == 1 ? link : null);
    }

    /// <summary>Rows that entered the object set since the last check (the first check only remembers the members).</summary>
    public async Task<ReaderOutput> ObjectSetAsync(StoredSchedule s, ScheduleReader reader, CancellationToken ct)
    {
        var name = s.Source.Set!;
        var def = await CallAsync(reader, ScheduleInvoker.SetGet, "GET", $"/api/object-sets/{name}", new() { ["name"] = name }, null, null, 1024 * 1024, ct);
        if (!def.IsSuccess) return Problem(def);
        string targetId, caption;
        using (var doc = JsonDocument.Parse(def.Body))
        {
            targetId = doc.RootElement.GetProperty("targetEntity").GetString()!;
            caption = doc.RootElement.GetProperty("caption").GetString()!;
        }
        if (runtime.Registry.Find(targetId) is not { Key: not null } target) return ReaderOutput.Failed("Unknown entity.", unavailable: true);
        var rows = await RowsAsync(reader, ScheduleInvoker.SetRows, $"/api/object-sets/{name}/rows", new() { ["name"] = name }, target, null, [], ct);
        if (rows.Error is { } error) return error;
        var previous = State(s.StateJson, out var known);
        var state = StateJson(rows.Items.ToDictionary(r => r.Id, _ => ""));
        if (!known) return new ReaderOutput(ScheduleRunStatus.Empty, "", "", StateJson: state);
        var added = rows.Items.Where(r => !previous.ContainsKey(r.Id)).ToList();
        if (added.Count == 0) return new ReaderOutput(ScheduleRunStatus.Empty, "", "", StateJson: state);
        var output = Lines(reader, Title(reader, ScheduleMessageCodes.ObjectSetTitle, ("set", caption), ("count", Count(reader, added.Count))),
            [.. added.Select(r => r.Display)], added.Count == 1 ? (target.Id, added[0].Id) : null);
        return output with { StateJson = state };
    }

    /// <summary>State-machine transitions of the watched objects since the last check (the first check only remembers the states).</summary>
    public async Task<ReaderOutput> WatchAsync(StoredSchedule s, ScheduleReader reader, CancellationToken ct)
    {
        if (runtime.Registry.Find(s.Source.Entity!) is not { Key: { } key } entity) return ReaderOutput.Failed("Unknown entity.", unavailable: true);
        var machines = runtime.Registry.StateMachines.Where(m => m.EntityId == entity.Id).ToList();
        if (machines.Count == 0) return ReaderOutput.Failed("The entity has no state machine.", unavailable: true);
        var parts = new List<string>();
        if (s.Source.Ids is { Count: > 0 } ids)
            parts.Add(ScheduleJson.ToJson(w =>
            {
                w.WriteStartObject();
                w.WriteString("field", key.Name);
                w.WriteString("op", "in");
                w.WriteStartArray("values");
                foreach (var id in ids) w.WriteStringValue(id);
                w.WriteEndArray();
                w.WriteEndObject();
            }));
        if (s.Source.FilterJson is { } filter) parts.Add(filter);
        var filterJson = parts.Count == 1 ? parts[0] : "{\"and\":[" + string.Join(",", parts) + "]}";
        var members = machines.Select(m => entity.Members[m.MemberIndex]).ToList();
        var rows = await RowsAsync(reader, ScheduleInvoker.Query, $"/api/data/{entity.Id}/query", new() { ["entityId"] = entity.Id }, entity, filterJson,
            members, ct);
        if (rows.Error is { } error) return error;
        var previous = State(s.StateJson, out var known);
        var state = StateJson(rows.Items.ToDictionary(r => r.Id, r => r.States));
        var lines = new List<string>();
        (string, Guid)? link = null;
        if (known)
            foreach (var r in rows.Items)
                if (previous.TryGetValue(r.Id, out var before) && before != r.States)
                {
                    var from = before.Split('|');
                    var to = r.States.Split('|');
                    for (var i = 0; i < members.Count && i < from.Length && i < to.Length; i++)
                        if (from[i] != to[i]) lines.Add($"{r.Display}: {reader.Format.Value(members[i], from[i])} → {reader.Format.Value(members[i], to[i])}");
                    link ??= (entity.Id, r.Id);
                }
        if (lines.Count == 0) return new ReaderOutput(ScheduleRunStatus.Empty, "", "", StateJson: state);
        var output = Lines(reader, Title(reader, ScheduleMessageCodes.WatchTitle, ("name", s.Name), ("count", Count(reader, lines.Count))), lines,
            lines.Count == 1 ? link : null);
        return output with { StateJson = state };
    }

    private sealed record WatchRow(Guid Id, string Display, string States);

    /// <summary>Key, display value and (watch) state values of up to <c>MaxWatchRows</c> rows, through the reader's API.</summary>
    private async Task<(List<WatchRow> Items, ReaderOutput? Error)> RowsAsync(ScheduleReader reader, RequestDelegate handler, string path,
        Microsoft.AspNetCore.Routing.RouteValueDictionary routes, EntityDescriptor entity, string? filterJson, IReadOnlyList<MemberDescriptor> states,
        CancellationToken ct)
    {
        var key = entity.Key!.Name;
        var display = entity.Display.Name;
        var body = ScheduleJson.ToJson(w =>
        {
            w.WriteStartObject();
            if (filterJson is not null) { w.WritePropertyName("filter"); w.WriteRawValue(filterJson); }
            w.WriteStartArray("select");
            w.WriteStringValue(key);
            if (display != key) w.WriteStringValue(display);
            foreach (var m in states) w.WriteStringValue(m.Name);
            w.WriteEndArray();
            w.WriteNumber("take", Options.MaxWatchRows);
            w.WriteEndObject();
        });
        var result = await CallAsync(reader, handler, "POST", path, routes, null, Encoding.UTF8.GetBytes(body), 16 * 1024 * 1024, ct);
        if (!result.IsSuccess) return ([], Problem(result));
        var items = new List<WatchRow>();
        using var doc = JsonDocument.Parse(result.Body);
        foreach (var row in doc.RootElement.GetProperty("rows").EnumerateArray())
        {
            if (!row.TryGetProperty(key, out var id) || !id.TryGetGuid(out var g)) continue;
            var name = row.TryGetProperty(display, out var d) ? Plain(d) : g.ToString("D");
            items.Add(new WatchRow(g, name, string.Join('|', states.Select(m => row.TryGetProperty(m.Name, out var v) ? Plain(v) : ""))));
        }
        return (items, null);
    }

    private static string Plain(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.String => e.GetString() ?? "",
        JsonValueKind.Null or JsonValueKind.Undefined => "",
        _ => e.GetRawText(),
    };

    /// <summary>The remembered map <c>{"seen":{"id":"state"}}</c>; <paramref name="known"/> is false before the first check.</summary>
    private static Dictionary<Guid, string> State(string json, out bool known)
    {
        var map = new Dictionary<Guid, string>();
        known = false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("seen", out var seen) || seen.ValueKind != JsonValueKind.Object) return map;
            known = true;
            foreach (var p in seen.EnumerateObject())
                if (Guid.TryParse(p.Name, out var id)) map[id] = p.Value.GetString() ?? "";
        }
        catch (JsonException)
        {
        }
        return map;
    }

    private static string StateJson(Dictionary<Guid, string> seen) => ScheduleJson.ToJson(w =>
    {
        w.WriteStartObject();
        w.WriteStartObject("seen");
        foreach (var (id, value) in seen) w.WriteString(id.ToString("D"), value);
        w.WriteEndObject();
        w.WriteEndObject();
    });

    private static string Count(ScheduleReader reader, int count) => reader.Format.Number(count, 0);

    /// <summary>A notification of up to <c>MaxDigestItems</c> lines (text and HTML list).</summary>
    private ReaderOutput Lines(ScheduleReader reader, string title, IReadOnlyList<string> lines, (string, Guid)? link)
    {
        var shown = lines.Take(Options.MaxDigestItems).ToList();
        if (lines.Count > shown.Count)
            shown.Add(reader.Text.Message(ScheduleMessageCodes.More, ScheduleMessageCodes.English[ScheduleMessageCodes.More],
                ("count", Count(reader, lines.Count - shown.Count))));
        var html = "<ul>" + string.Concat(shown.Select(l => "<li>" + WebUtility.HtmlEncode(l) + "</li>")) + "</ul>";
        return new ReaderOutput(ScheduleRunStatus.Ok, title, string.Join('\n', shown), html, Link: link);
    }
}
