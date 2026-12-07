using System.Buffers;
using System.Text.Json;
using Keel.Metadata;
using Keel.Runtime.Telemetry;
using Keel.Runtime.Views;
using Keel.Views;

namespace Keel.Runtime.Dashboards;

/// <summary>
/// Converts a code dashboard (<see cref="Keel.Views.Dashboard"/>, its caller-visible widgets) into an editable v1 document:
/// KPI → <c>stat</c> (entity query with the aggregate; a comparison becomes <c>compare</c> over the comparison member with the widget's own
/// time: rolling <c>now-{days}d</c> or the calendar period), chart → <c>bar</c> / <c>pie</c> (<c>options.donut</c>), list → <c>list</c>
/// (<c>options.view</c>), trend → <c>timeseries</c> (telemetry query of the trend chart's members, split and bucket; widget time
/// <c>now-{range}</c>), text → <c>markdown</c> (<c>options.content</c>). Spans of the 12-column grid double on the 24-column grid; items
/// flow left to right, a new row starting below the tallest item of the previous one.
/// </summary>
public static class DashboardFromCode
{
    /// <param name="caption">The caller's caption of the dashboard / a widget (translations resolved by the caller).</param>
    /// <param name="markdown">The caller's text of a text widget.</param>
    public static DashboardDocument Convert(ModelRegistry registry, DashboardDefinition dashboard, IReadOnlyList<DashboardWidgetSpec> widgets,
        string caption, Func<DashboardWidgetSpec, string> widgetCaption, Func<DashboardWidgetSpec, string> markdown)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(dashboard);
        ArgumentNullException.ThrowIfNull(widgets);
        ArgumentNullException.ThrowIfNull(widgetCaption);
        ArgumentNullException.ThrowIfNull(markdown);
        var elements = new List<KeyValuePair<string, DashboardWidget>>();
        var items = new List<GridItem>();
        int x = 0, y = 0, rowHeight = 0;
        foreach (var spec in widgets)
        {
            if (Widget(registry, spec, widgetCaption(spec), markdown) is not { } widget) continue;
            var w = Math.Clamp(spec.Span * 2, 2, DashboardRules.Columns);
            var h = spec.Kind switch { DashboardWidgetKind.Kpi => 4, DashboardWidgetKind.Text => 6, _ => 9 };
            if (x + w > DashboardRules.Columns)
            {
                x = 0;
                y += rowHeight;
                rowHeight = 0;
            }
            var id = DashboardRules.IsId(spec.Id) ? spec.Id : Clip("w" + spec.Id, 64);
            elements.Add(new(id, widget));
            items.Add(new GridItem(id, x, y, w, h));
            x += w;
            rowHeight = Math.Max(rowHeight, h);
        }
        return new DashboardDocument
        {
            Title = LocalText.Of(Clip(caption, DashboardRules.MaxTitle)),
            Time = new DashboardTime { From = "now-24h", Refresh = dashboard.RefreshSeconds > 0 ? Math.Max(5, dashboard.RefreshSeconds) : null },
            Elements = elements,
            Sections = [new DashboardSection { Id = "main", Items = items }],
        };
    }

    private static DashboardWidget? Widget(ModelRegistry registry, DashboardWidgetSpec s, string caption, Func<DashboardWidgetSpec, string> markdown)
    {
        var title = LocalText.Of(Clip(caption, DashboardRules.MaxTitle));
        var filter = s.Criteria is { } criteria ? DashboardCriteria.ToJson(criteria) : null;
        switch (s.Kind)
        {
            case DashboardWidgetKind.Kpi:
            {
                var compare = s.CompareMember is not null && (s.CompareDays > 0 || s.ComparePeriod != ComparePeriod.None);
                var from = s.ComparePeriod switch
                {
                    ComparePeriod.Day => "today",
                    ComparePeriod.Week => "thisWeek",
                    ComparePeriod.Month => "thisMonth",
                    ComparePeriod.Quarter => "thisQuarter",
                    ComparePeriod.Year => "thisYear",
                    _ => s.CompareDays > 0 ? $"now-{s.CompareDays}d" : null,
                };
                return new DashboardWidget
                {
                    Type = "stat",
                    Title = title,
                    Queries =
                    [
                        new EntityQuery
                        {
                            Ref = "A", Entity = s.EntityId!, Filter = filter, Aggregates = [Aggregate(s)],
                            TimeField = compare ? s.CompareMember : null, Compare = compare ? true : null,
                        },
                    ],
                    Time = compare && from is not null ? new WidgetTime(from, null, s.CompareTimeZone, null) : null,
                };
            }
            case DashboardWidgetKind.Chart:
            {
                var pie = s.ChartKind is DashboardChartKind.Pie or DashboardChartKind.Donut;
                return new DashboardWidget
                {
                    Type = pie ? "pie" : "bar",
                    Title = title,
                    Queries =
                    [
                        new EntityQuery
                        {
                            Ref = "A", Entity = s.EntityId!, Filter = filter, GroupBy = s.GroupBy, Aggregates = [Aggregate(s)],
                            Take = s.Take > 0 ? Math.Min(s.Take, DashboardRules.MaxTake) : null,
                        },
                    ],
                    Options = s.ChartKind == DashboardChartKind.Donut ? Options(w => w.WriteBoolean("donut", true))
                        : s.ChartKind == DashboardChartKind.Line ? Options(w => w.WriteString("style", "line")) : null,
                };
            }
            case DashboardWidgetKind.List:
                return new DashboardWidget
                {
                    Type = "list",
                    Title = title,
                    Queries =
                    [
                        new EntityQuery
                        {
                            Ref = "A", Entity = s.EntityId!, Filter = filter,
                            Sort = s.SortMember is { } sort ? [new QuerySort(sort, s.SortDescending ? true : null)] : null,
                            Take = s.Take > 0 ? Math.Min(s.Take, DashboardRules.MaxTake) : null,
                        },
                    ],
                    Options = s.View is { } view ? Options(w => w.WriteString("view", view)) : null,
                };
            case DashboardWidgetKind.Trend:
            {
                if (s.EntityId is null || registry.Find(s.EntityId) is not { } entity
                    || entity.TrendCharts.FirstOrDefault(c => c.Name == s.TrendChart) is not { } chart) return null;
                var fn = SeriesBuckets.FunctionName(chart.Aggregate);
                return new DashboardWidget
                {
                    Type = "timeseries",
                    Title = title,
                    Queries =
                    [
                        new TelemetryQuery
                        {
                            Ref = "A", Entity = entity.Id, Series = [.. chart.Members.Select(m => new SeriesSpec(entity.Members[m].Name, fn))],
                            SplitBy = chart.SplitBy >= 0 ? entity.Members[chart.SplitBy].Name : null, Bucket = s.Bucket,
                        },
                    ],
                    Time = new WidgetTime("now-" + (s.Range ?? chart.DefaultRange), null, null, null),
                    Options = chart.Envelope && fn is "avg" ? Options(w => w.WriteBoolean("envelope", true)) : null,
                };
            }
            case DashboardWidgetKind.Text:
                return new DashboardWidget { Type = "markdown", Title = s.Caption is null ? null : title, Options = Options(w => w.WriteString("content", markdown(s))) };
            default:
                return null;
        }
    }

    private static QueryAggregate Aggregate(DashboardWidgetSpec s) => s.Aggregate switch
    {
        DashboardAggregate.Sum => new(s.Member, "sum"),
        DashboardAggregate.Avg => new(s.Member, "avg"),
        DashboardAggregate.Min => new(s.Member, "min"),
        DashboardAggregate.Max => new(s.Member, "max"),
        _ => new(null, "count"),
    };

    private static string Options(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>(128);
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = DashboardJson.WriterEncoder }))
        {
            w.WriteStartObject();
            write(w);
            w.WriteEndObject();
        }
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static string Clip(string s, int max) => s.Length <= max ? s : s[..max];
}
