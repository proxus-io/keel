using System.Text.Json;
using Keel.AspNetCore.Files;
using Keel.Metadata;
using Keel.Runtime.I18n;
using Keel.Runtime.Json;
using Keel.Runtime.Query;
using Keel.Runtime.Security;
using Keel.Runtime.Views;
using Keel.Security;
using Keel.Views;

namespace Keel.AspNetCore.Meta;

/// <summary>
/// The <c>"dashboards"</c> of <c>/api/meta</c> and the <c>"attachments"</c> of an entity, trimmed for the caller. A widget is written only
/// when <see cref="DashboardRegistry.Visible"/> allows it (nothing about hidden widgets leaves the server); a dashboard without visible
/// widgets is left out.
/// <code>
/// "dashboards":[{"id","caption","navigationGroup"?,"navigationCaption"?,"order","refreshSeconds","widgets":[
///   {"id","kind":"kpi","caption","span","entity","aggregate":"count|sum|avg|min|max","member"?,"filter"?,"compare"?:{"member","days" | "period":"day|week|month|quarter|year","timeZone"?}}
/// | {"id","kind":"chart","caption","span","entity","groupBy","chart":"bar|line|pie|donut","aggregate","member"?,"top","filter"?}
/// | {"id","kind":"list","caption","span","entity","view"?,"sort"?:{"field","desc"},"take","filter"?}
/// | {"id","kind":"trend","caption","span","entity","chart","range","bucket"?}
/// | {"id","kind":"text","caption","span","markdown"}]}]
/// "attachments":{"canChange","maxBytes","maxCount","accept":[..]}   (per entity; canChange = type-level write)
/// </code>
/// </summary>
internal static class MetaDashboardWriter
{
    private static readonly CriteriaContext Context =
        CriteriaContext.For(new CurrentUser(Guid.Empty, Guid.Empty, "meta", []), DateTimeOffset.UnixEpoch);

    public static void Write(Utf8JsonWriter w, ModelRegistry registry, IReadOnlyList<DashboardDefinition> dashboards,
        EffectivePermissions permissions, TextSource text)
    {
        if (dashboards.Count == 0) return;
        w.WriteStartArray("dashboards");
        foreach (var d in dashboards)
        {
            var widgets = DashboardRegistry.Visible(registry, d, permissions, Context);
            if (widgets.Count == 0) continue;
            w.WriteStartObject();
            w.WriteString("id", d.Id);
            w.WriteString("caption", text.Find(TextSource.Keys.Dashboard(d.Id)) ?? d.Caption);
            if (d.NavigationGroup is { } group)
            {
                w.WriteString("navigationGroup", group);
                w.WriteString("navigationCaption", text.Nav(group));
            }
            w.WriteNumber("order", d.Order);
            w.WriteNumber("refreshSeconds", d.RefreshSeconds);
            w.WriteStartArray("widgets");
            foreach (var widget in widgets) WriteWidget(w, d, widget, text);
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    private static void WriteWidget(Utf8JsonWriter w, DashboardDefinition d, DashboardWidgetSpec s, TextSource text)
    {
        var key = TextSource.Keys.DashboardWidget(d.Id, s.Id);
        w.WriteStartObject();
        w.WriteString("id", s.Id);
        w.WriteString("kind", s.Kind switch
        {
            DashboardWidgetKind.Kpi => "kpi",
            DashboardWidgetKind.Chart => "chart",
            DashboardWidgetKind.List => "list",
            DashboardWidgetKind.Trend => "trend",
            _ => "text",
        });
        w.WriteString("caption", text.Find(key) ?? s.Caption ?? ViewIds.Words(s.Id));
        w.WriteNumber("span", s.Span);
        if (s.EntityId is { } entity) w.WriteString("entity", entity);
        switch (s.Kind)
        {
            case DashboardWidgetKind.Kpi:
                WriteAggregate(w, s);
                if (s.CompareMember is { } compare)
                {
                    w.WriteStartObject("compare");
                    w.WriteString("member", compare);
                    if (s.ComparePeriod != ComparePeriod.None)
                        w.WriteString("period", s.ComparePeriod switch
                        {
                            ComparePeriod.Day => "day",
                            ComparePeriod.Week => "week",
                            ComparePeriod.Month => "month",
                            ComparePeriod.Quarter => "quarter",
                            _ => "year",
                        });
                    else w.WriteNumber("days", s.CompareDays);
                    if (s.CompareTimeZone is { } zone) w.WriteString("timeZone", zone);
                    w.WriteEndObject();
                }
                break;
            case DashboardWidgetKind.Chart:
                w.WriteString("groupBy", s.GroupBy);
                w.WriteString("chart", s.ChartKind switch
                {
                    DashboardChartKind.Line => "line",
                    DashboardChartKind.Pie => "pie",
                    DashboardChartKind.Donut => "donut",
                    _ => "bar",
                });
                WriteAggregate(w, s);
                w.WriteNumber("top", s.Take);
                break;
            case DashboardWidgetKind.List:
                if (s.View is not null) w.WriteString("view", ViewIds.For(s.EntityId!, ViewKind.List, s.View));
                if (s.SortMember is { } sort)
                {
                    w.WriteStartObject("sort");
                    w.WriteString("field", sort);
                    w.WriteBoolean("desc", s.SortDescending);
                    w.WriteEndObject();
                }
                w.WriteNumber("take", s.Take);
                break;
            case DashboardWidgetKind.Trend:
                w.WriteString("chart", s.TrendChart);
                w.WriteString("range", s.Range);
                if (s.Bucket is { } bucket) w.WriteString("bucket", bucket);
                break;
            case DashboardWidgetKind.Text:
                w.WriteString("markdown", text.Find(key + ".text") ?? s.Markdown);
                break;
        }
        if (s.Criteria is { } criteria)
        {
            w.WritePropertyName("filter");
            CriteriaJson.Write(w, criteria);
        }
        w.WriteEndObject();
    }

    private static void WriteAggregate(Utf8JsonWriter w, DashboardWidgetSpec s)
    {
        w.WriteString("aggregate", s.Aggregate switch
        {
            DashboardAggregate.Sum => "sum",
            DashboardAggregate.Avg => "avg",
            DashboardAggregate.Min => "min",
            DashboardAggregate.Max => "max",
            _ => "count",
        });
        if (s.Aggregate != DashboardAggregate.Count) w.WriteString("member", s.Member);
    }

    /// <summary>The entity's <c>"attachments"</c> when it has them, the feature is on and the caller may see them.</summary>
    public static void WriteAttachments(Utf8JsonWriter w, EntityDescriptor e, EffectivePermissions permissions, MetaLocale locale)
    {
        if (locale.Attachments is not { Enabled: true } options || e.Attachments is not { } attachments || !permissions.CanReadAttachments(e)) return;
        w.WriteStartObject("attachments");
        w.WriteBoolean("canChange", permissions.For(e).CanWrite);
        w.WriteNumber("maxBytes", options.MaxBytesOf(attachments, locale.FilesHardMaxBytes));
        w.WriteNumber("maxCount", options.MaxCountOf(attachments));
        w.WriteStartArray("accept");
        foreach (var a in options.AcceptOf(attachments)) w.WriteStringValue(a);
        w.WriteEndArray();
        w.WriteEndObject();
    }
}
