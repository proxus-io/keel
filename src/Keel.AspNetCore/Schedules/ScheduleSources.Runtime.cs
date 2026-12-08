using System.Net;
using System.Text;
using System.Text.Json;
using Keel.AspNetCore.Http;
using Keel.Runtime.Dashboards;
using Keel.Runtime.I18n;
using Keel.Runtime.Schedules;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Keel.AspNetCore.Schedules;

/// <summary>
/// KPI snapshots of runtime (user-built) dashboards: the <c>dashboard</c> source names a dashboard uuid instead of <c>Module.Name</c>.
/// The document is read through <c>GET /api/dashboards/{id}</c> and its visible <c>stat</c> widgets run through
/// <c>POST /api/dashboards/query</c>, both AS THE READER — so a dashboard (or widget) the reader cannot see is unavailable, exactly as in
/// the UI. Variables take their defaults (<c>all</c> when the variable allows it); context dashboards need an object and are not offered.
/// </summary>
internal sealed partial class ScheduleSources
{
    private static readonly RequestDelegate RuntimeDashboardGet = KeelHandler.Wrap("schedule.dashboard.get", Dashboards.DashboardEndpoints.GetAsync);
    private static readonly RequestDelegate RuntimeDashboardQuery = KeelHandler.Wrap("schedule.dashboard.query", Dashboards.DashboardQueryEndpoints.QueryAsync);
    private const int MaxSnapshotQueries = 32;

    /// <summary>Is the source a runtime dashboard (a uuid)?</summary>
    private static bool IsRuntimeDashboard(string? id, out Guid guid) => Guid.TryParseExact(id, "D", out guid);

    /// <summary>The reader's dashboard (title, visible stat widgets and the batch query body), or the reason it is unavailable.</summary>
    private async Task<(string? Title, List<StatWidget> Stats, byte[]? Body, ReaderOutput? Failure)> RuntimeSnapshotAsync(
        ScheduleReader reader, Guid id, CancellationToken ct)
    {
        if (!runtime.DashboardsActive) return (null, [], null, ReaderOutput.Failed("Unknown dashboard.", unavailable: true));
        var result = await CallAsync(reader, RuntimeDashboardGet, "GET", $"/api/dashboards/{id:D}", new() { ["id"] = id.ToString("D") }, null, null,
            1024 * 1024, ct);
        if (!result.IsSuccess) return (null, [], null, Problem(result));
        using var record = JsonDocument.Parse(result.Body);
        var root = record.RootElement;
        var hidden = root.GetProperty("hiddenElements").EnumerateArray().Select(e => e.GetString()).ToHashSet(StringComparer.Ordinal);
        var doc = DashboardJson.Parse(Encoding.UTF8.GetBytes(root.GetProperty("doc").GetRawText()));
        var title = root.GetProperty("title").GetString();
        if (doc.ContextEntity is not null) return (title, [], null, ReaderOutput.Failed("A context dashboard needs an object.", unavailable: true));
        var stats = new List<StatWidget>();
        var body = ScheduleJson.ToJson(w =>
        {
            w.WriteStartObject();
            w.WriteStartObject("time");
            w.WriteString("from", doc.Time.From);
            if (doc.Time.To is { } to) w.WriteString("to", to);
            if (doc.Time.Zone is { } zone) w.WriteString("zone", zone);
            w.WriteEndObject();
            WriteDefaults(w, doc);
            w.WriteStartArray("queries");
            foreach (var (widgetId, widget) in doc.Elements)
            {
                if (widget.Type != "stat" || hidden.Contains(widgetId) || widget.Queries is not [var query, ..] || stats.Count >= MaxSnapshotQueries) continue;
                // Expressions and transformations are computed in the browser: the server could only snapshot a different number.
                if (widget.Queries.Any(q => q is ExpressionQuery) || widget.Transformations is { Count: > 0 }) continue;
                var defaults = widget.FieldConfig?.Defaults;
                stats.Add(new StatWidget(widgetId, widget.Title?.Resolve(reader.Text.Locale), defaults?.Decimals, defaults?.Unit));
                w.WriteStartObject();
                w.WriteString("widget", widgetId);
                w.WritePropertyName("query");
                DashboardJson.WriteQuery(w, query);
                if (widget.Time is { } t)
                {
                    w.WriteStartObject("time");
                    w.WriteString("from", t.From);
                    if (t.To is { } tt) w.WriteString("to", tt);
                    if (t.Zone is { } tz) w.WriteString("zone", tz);
                    w.WriteEndObject();
                }
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        });
        return stats.Count == 0
            ? (title, stats, null, ReaderOutput.Failed("No key figure of the dashboard is visible.", unavailable: true))
            : (title, stats, Encoding.UTF8.GetBytes(body), null);
    }

    private static void WriteDefaults(Utf8JsonWriter w, DashboardDocument doc)
    {
        if (doc.Variables is not { Count: > 0 } variables) return;
        w.WriteStartObject("variables");
        foreach (var v in variables)
        {
            IReadOnlyList<string>? values = v switch
            {
                ObjectVariable o when o.DefaultToken == "all" || (o.Default is null && o.IncludeAll == true) => ["$__all"],
                ObjectVariable o => o.Default,
                ChoiceVariable c => c.Default ?? (c.Options is [var first, ..] ? [first.Value] : null),
                TextVariable t => t.Default is { } d ? [d] : null,
                _ => null,
            };
            if (values is null) continue;
            w.WriteStartArray(v.Name);
            foreach (var value in values) w.WriteStringValue(value);
            w.WriteEndArray();
        }
        w.WriteEndObject();
    }

    /// <summary>A KPI snapshot of runtime dashboard <paramref name="id"/>: each visible stat widget's value (and previous value).</summary>
    private async Task<ReaderOutput> RuntimeDashboardAsync(StoredSchedule s, ScheduleReader reader, Guid id, DateTimeOffset now, CancellationToken ct)
    {
        var (title, stats, body, failure) = await RuntimeSnapshotAsync(reader, id, ct);
        if (failure is not null) return failure;
        var result = await CallAsync(reader, RuntimeDashboardQuery, "POST", "/api/dashboards/query", new RouteValueDictionary(), null, body,
            4 * 1024 * 1024, ct);
        if (!result.IsSuccess) return Problem(result);
        using var response = JsonDocument.Parse(result.Body);
        var values = new Dictionary<string, (double? Value, double? Previous, bool Compare, string? Unit)>(StringComparer.Ordinal);
        foreach (var r in response.RootElement.GetProperty("results").EnumerateArray())
        {
            var widget = r.GetProperty("widget").GetString()!;
            if (values.ContainsKey(widget) || r.GetProperty("status").GetString() != "ok") continue;
            values[widget] = StatValue(r.GetProperty("frame"));
        }
        var text = new StringBuilder().AppendLine(reader.Format.DateTime(now));
        var html = new StringBuilder("<table style=\"border-collapse:collapse\">");
        foreach (var (widgetId, caption, decimals, configUnit) in stats)
        {
            values.TryGetValue(widgetId, out var v);
            var unit = UnitSymbol(configUnit ?? v.Unit);
            string Show(double? x) => x is { } n
                ? reader.Format.Number(n, decimals ?? (Math.Abs(n) >= 100 || n == Math.Floor(n) ? 0 : 2), fixedDecimals: decimals is not null) + (unit is null ? "" : unit == "%" ? "%" : " " + unit)
                : "–";
            var change = v.Value is { } c && v.Previous is { } b && b != 0 ? " (" + (c >= b ? "+" : "") + reader.Format.Number((c - b) / Math.Abs(b) * 100, 1) + " %)" : "";
            var value = Show(v.Value) + change;
            var previous = v.Compare ? Show(v.Previous) : null;
            var name = caption ?? widgetId;
            text.Append(name).Append(": ").Append(value).AppendLine(previous is null ? "" : " / " + previous);
            html.Append("<tr><td style=\"padding:4px 12px 4px 0\">").Append(WebUtility.HtmlEncode(name)).Append("</td><td style=\"padding:4px 12px;font-weight:600;text-align:right\">")
                .Append(WebUtility.HtmlEncode(value)).Append("</td><td style=\"padding:4px 0;color:#666;text-align:right\">")
                .Append(WebUtility.HtmlEncode(previous ?? "")).Append("</td></tr>");
        }
        html.Append("</table>");
        return new ReaderOutput(ScheduleRunStatus.Ok, Title(reader, ScheduleMessageCodes.DashboardTitle, ("name", title ?? s.Name)), text.ToString().TrimEnd(),
            html.ToString());
    }

    /// <summary>
    /// The stat value of a frame: the first aggregate (else <c>count</c>, else the first number) of the first row — of a time series the
    /// latest value, as the stat widget shows by default — its previous value and the field's unit.
    /// </summary>
    private static (double? Value, double? Previous, bool Compare, string? Unit) StatValue(JsonElement frame)
    {
        JsonElement? pick = null;
        var series = false;
        foreach (var f in frame.GetProperty("fields").EnumerateArray())
        {
            if (f.GetProperty("type").GetString() == "time") series = true;
            if (f.GetProperty("type").GetString() != "number") continue;
            var name = f.GetProperty("name").GetString();
            if (pick is null || (name != "count" && pick.Value.GetProperty("name").GetString() == "count")) pick = f;
            if (name != "count") break;
        }
        if (pick is not { } field) return (null, null, false, null);
        var unit = field.TryGetProperty("unit", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() : null;
        var values = field.GetProperty("values");
        double? value = null;
        for (var i = series ? values.GetArrayLength() - 1 : 0; i >= 0 && i < values.GetArrayLength(); i += series ? -1 : 1)
        {
            if (values[i].ValueKind == JsonValueKind.Number) value = values[i].GetDouble();
            if (value is not null || !series) break;
        }
        var fieldName = field.GetProperty("name").GetString()!;
        if (!frame.TryGetProperty("previous", out var previous) || !previous.TryGetProperty(fieldName, out var p)) return (value, null, false, unit);
        return (value, p.ValueKind == JsonValueKind.Number ? p.GetDouble() : null, true, unit);
    }

    /// <summary>A stat widget of a snapshot: id, caption and its field config's decimals and unit.</summary>
    private sealed record StatWidget(string Id, string? Caption, int? Decimals, string? Unit);

    /// <summary>The display symbol of a widget unit (UCUM codes the dashboards use; currencies and durations stay plain numbers).</summary>
    private static string? UnitSymbol(string? unit) => unit switch
    {
        null or "" or "currency" or "duration" => null,
        "percent" or "%" => "%",
        "Cel" => "°C",
        "[degF]" => "°F",
        "kW.h" => "kWh",
        "m3" => "m³",
        "m3/h" => "m³/h",
        "1/min" or "{rpm}" => "rpm",
        "{pcs}" => "pcs",
        _ => unit.Length <= 16 ? unit : null,
    };

    /// <summary>Save-time probe of a runtime dashboard source: readable, not a context dashboard, with a visible stat widget.</summary>
    private async Task<string?> RuntimeDashboardProbeAsync(ScheduleReader reader, Guid id, string unavailable, CancellationToken ct)
    {
        var (_, _, _, failure) = await RuntimeSnapshotAsync(reader, id, ct);
        return failure is null ? null : failure.Error ?? unavailable;
    }
}
