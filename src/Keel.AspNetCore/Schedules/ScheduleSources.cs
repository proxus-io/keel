using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Keel.AspNetCore.Http;
using Keel.Metadata;
using Keel.Runtime.I18n;
using Keel.Runtime.Json;
using Keel.Runtime.Schedules;
using Keel.Runtime.Views;
using Keel.Views;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Keel.AspNetCore.Schedules;

/// <summary>What one source produced for one reader: the notification texts, an optional file and link, the subscription memory.</summary>
internal sealed record ReaderOutput(ScheduleRunStatus Status, string Title, string Text, string? Html = null, byte[]? File = null,
    string? FileName = null, string? ContentType = null, (string Entity, Guid Id)? Link = null, string? StateJson = null, string? Error = null)
{
    /// <summary>The source is not (or no longer) available to the reader: 400 / 403 / 404 of the API.</summary>
    public bool Unavailable { get; init; }

    public static ReaderOutput Failed(string error, bool unavailable = false) => new(ScheduleRunStatus.Failed, "", "", Error: error) { Unavailable = unavailable };
}

/// <summary>
/// The report kinds and subscription checks. Every read goes through the REST handler as the reader (<see cref="ScheduleInvoker"/>), so
/// permissions, criteria, object sets, member masks and limits are exactly the API's; texts are rendered in the reader's language,
/// numbers and dates in the reader's formatting locale and the schedule's zone (<see cref="ReaderFormat"/>).
/// </summary>
internal sealed partial class ScheduleSources(KeelRuntime runtime, IServiceProvider services)
{
    private KeelScheduleOptions Options => runtime.Options.Schedules;

    private Task<InvokeResult> CallAsync(ScheduleReader reader, RequestDelegate handler, string method, string path, RouteValueDictionary routes,
        string? query, byte[]? body, long maxBytes, CancellationToken ct) =>
        ScheduleInvoker.InvokeAsync(services, reader.Identity, reader.Text.Locale, handler, method, path, routes, query, body, maxBytes,
            Options.RunTimeout, ct);

    private static ReaderOutput Problem(InvokeResult r) => r.Status switch
    {
        400 or 403 or 404 => ReaderOutput.Failed(ProblemText(r) ?? "The source is not available.", unavailable: true),
        413 => ReaderOutput.Failed("The report exceeds Keel:Schedules:MaxFileBytes."),
        504 => ReaderOutput.Failed("The report timed out."),
        _ => ReaderOutput.Failed(ProblemText(r) ?? $"The report failed ({r.Status})."),
    };

    private static string? ProblemText(InvokeResult r)
    {
        try
        {
            using var doc = JsonDocument.Parse(r.Body);
            return doc.RootElement.TryGetProperty("detail", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>A list export (CSV / XLSX) of the source query, time-stamped in the schedule's zone.</summary>
    public async Task<ReaderOutput> ExportAsync(StoredSchedule s, ScheduleReader reader, DateTimeOffset now, CancellationToken ct)
    {
        var src = s.Source;
        var zone = reader.Format.Zone;
        var query = $"?format={s.Format}&tz={Uri.EscapeDataString(Keel.Runtime.Time.KeelTimeZones.IdOf(zone))}";
        var result = await CallAsync(reader, ScheduleInvoker.Export, "POST", $"/api/data/{src.Entity}/export", new() { ["entityId"] = src.Entity },
            query, Encoding.UTF8.GetBytes(src.QueryJson ?? "{}"), Options.MaxFileBytes, ct);
        if (!result.IsSuccess) return Problem(result);
        var fileName = result.FileName ?? $"{s.Name}.{s.Format}";
        var time = reader.Format.DateTime(now);
        var body = reader.Text.Message(ScheduleMessageCodes.ReportBody, ScheduleMessageCodes.English[ScheduleMessageCodes.ReportBody],
            ("name", s.Name), ("time", time), ("file", fileName));
        return new ReaderOutput(ScheduleRunStatus.Ok, Title(reader, ScheduleMessageCodes.ReportTitle, ("name", s.Name)), body,
            "<p>" + WebUtility.HtmlEncode(body) + "</p>", result.Body, fileName,
            s.Format == "csv" ? ExportEndpoints.CsvType : ExportEndpoints.XlsxType);
    }

    /// <summary>A KPI snapshot of a dashboard (code, or runtime by uuid): the reader's visible KPI widgets with their current (and previous) values.</summary>
    public async Task<ReaderOutput> DashboardAsync(StoredSchedule s, ScheduleReader reader, DateTimeOffset now, CancellationToken ct)
    {
        if (IsRuntimeDashboard(s.Source.Dashboard, out var runtimeId)) return await RuntimeDashboardAsync(s, reader, runtimeId, now, ct);
        var dashboard = runtime.Views.Dashboards.FirstOrDefault(d => d.Id == s.Source.Dashboard);
        if (dashboard is null) return ReaderOutput.Failed("Unknown dashboard.", unavailable: true);
        var ctx = Keel.Runtime.Query.CriteriaContext.For(reader.Identity.User, now);
        var kpis = DashboardRegistry.Visible(runtime.Registry, dashboard, reader.Permissions, ctx).Where(w => w.Kind == DashboardWidgetKind.Kpi).ToList();
        if (kpis.Count == 0) return ReaderOutput.Failed("No key figure of the dashboard is visible.", unavailable: true);
        var rows = new List<(string Caption, string Value, string? Previous)>();
        foreach (var w in kpis)
        {
            var entity = runtime.Registry.Get(w.EntityId!);
            var current = await KpiValueAsync(reader, entity, w, previous: false, now, ct);
            var before = w.CompareMember is null ? null : await KpiValueAsync(reader, entity, w, previous: true, now, ct);
            var decimals = w.Aggregate == DashboardAggregate.Count ? 0 : entity.FindMember(w.Member!)?.Scale ?? 2;
            string Show(double? v) => v is { } x ? reader.Format.Number(x, decimals) : "–";
            var change = current is { } c && before is { } b && b != 0 ? " (" + (c >= b ? "+" : "") + reader.Format.Number((c - b) / Math.Abs(b) * 100, 1) + " %)" : "";
            var caption = reader.Text.Find(TextSource.Keys.DashboardWidget(dashboard.Id, w.Id)) ?? w.Caption ?? w.Id;
            rows.Add((caption, Show(current) + change, w.CompareMember is null ? null : Show(before)));
        }
        var name = reader.Text.Find(TextSource.Keys.Dashboard(dashboard.Id)) ?? dashboard.Caption;
        var text = new StringBuilder().AppendLine(reader.Format.DateTime(now));
        var html = new StringBuilder("<table style=\"border-collapse:collapse\">");
        foreach (var (caption, value, previous) in rows)
        {
            text.Append(caption).Append(": ").Append(value).AppendLine(previous is null ? "" : " / " + previous);
            html.Append("<tr><td style=\"padding:4px 12px 4px 0\">").Append(WebUtility.HtmlEncode(caption)).Append("</td><td style=\"padding:4px 12px;font-weight:600;text-align:right\">")
                .Append(WebUtility.HtmlEncode(value)).Append("</td><td style=\"padding:4px 0;color:#666;text-align:right\">")
                .Append(WebUtility.HtmlEncode(previous ?? "")).Append("</td></tr>");
        }
        html.Append("</table>");
        return new ReaderOutput(ScheduleRunStatus.Ok, Title(reader, ScheduleMessageCodes.DashboardTitle, ("name", name)), text.ToString().TrimEnd(),
            html.ToString());
    }

    /// <summary>One KPI value through <c>/query</c> (totals): the widget filter, and for comparisons the current or previous period.</summary>
    private async Task<double?> KpiValueAsync(ScheduleReader reader, EntityDescriptor entity, DashboardWidgetSpec w, bool previous, DateTimeOffset now,
        CancellationToken ct)
    {
        var parts = new List<string>();
        if (w.Criteria is { } criteria) parts.Add(ScheduleJson.ToJson(x => CriteriaJson.Write(x, criteria)));
        string? zone = null;
        if (w.CompareMember is { } member)
        {
            if (w.ComparePeriod != ComparePeriod.None)
            {
                var (thisPeriod, lastPeriod) = w.ComparePeriod switch
                {
                    ComparePeriod.Day => ("today", "yesterday"),
                    ComparePeriod.Week => ("thisWeek", "lastWeek"),
                    ComparePeriod.Month => ("thisMonth", "lastMonth"),
                    ComparePeriod.Quarter => ("thisQuarter", "lastQuarter"),
                    _ => ("thisYear", "lastYear"),
                };
                parts.Add(ScheduleJson.ToJson(x =>
                {
                    x.WriteStartObject();
                    x.WriteString("field", member);
                    x.WriteString("op", "inPeriod");
                    x.WriteString("period", previous ? lastPeriod : thisPeriod);
                    x.WriteEndObject();
                }));
                zone = w.CompareTimeZone;
            }
            else
            {
                var days = Math.Max(1, w.CompareDays);
                var start = now.AddDays(-days);
                var isDate = entity.FindMember(member)?.DataType == DataType.Date;
                string Literal(DateTimeOffset at) => isDate
                    ? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, reader.Format.Zone).DateTime).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                    : at.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
                parts.Add(Compare(member, "ge", Literal(previous ? start.AddDays(-days) : start)));
                if (previous) parts.Add(Compare(member, "lt", Literal(start)));
            }
        }
        var aggregateField = w.Aggregate == DashboardAggregate.Count
            ? (entity.Key ?? (entity.TimeIndex >= 0 ? entity.Members[entity.TimeIndex] : entity.Display)).Name : w.Member!;
        var fn = w.Aggregate.ToString().ToLowerInvariant();
        var body = ScheduleJson.ToJson(x =>
        {
            x.WriteStartObject();
            if (parts.Count == 1) { x.WritePropertyName("filter"); x.WriteRawValue(parts[0]); }
            else if (parts.Count > 1)
            {
                x.WriteStartObject("filter");
                x.WriteStartArray("and");
                foreach (var p in parts) x.WriteRawValue(p);
                x.WriteEndArray();
                x.WriteEndObject();
            }
            x.WriteStartArray("aggregates");
            x.WriteStartObject();
            x.WriteString("field", aggregateField);
            x.WriteString("fn", fn);
            x.WriteEndObject();
            x.WriteEndArray();
            if (zone is not null) x.WriteString("timeZone", zone);
            x.WriteEndObject();
        });
        var result = await CallAsync(reader, ScheduleInvoker.Query, "POST", $"/api/data/{entity.Id}/query", new() { ["entityId"] = entity.Id }, null,
            Encoding.UTF8.GetBytes(body), 1024 * 1024, ct);
        if (!result.IsSuccess) return null;
        using var doc = JsonDocument.Parse(result.Body);
        if (!doc.RootElement.TryGetProperty("groups", out var groups) || groups.GetArrayLength() == 0) return null;
        var g = groups[0];
        if (w.Aggregate == DashboardAggregate.Count) return g.TryGetProperty("count", out var count) ? count.GetDouble() : null;
        if (!g.TryGetProperty("aggregates", out var aggregates)) return null;
        foreach (var a in aggregates.EnumerateObject())
            return a.Value.ValueKind == JsonValueKind.Number ? a.Value.GetDouble() : null;
        return null;
    }

    private static string Compare(string field, string op, string value) => ScheduleJson.ToJson(x =>
    {
        x.WriteStartObject();
        x.WriteString("field", field);
        x.WriteString("op", op);
        x.WriteString("value", value);
        x.WriteEndObject();
    });

    private static string Title(ScheduleReader reader, string code, params ReadOnlySpan<(string, string)> args) =>
        reader.Text.Message(code, ScheduleMessageCodes.English[code], args);
}
