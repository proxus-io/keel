using Keel.Criteria;

namespace Keel.Views;

/// <summary>
/// A dashboard declared in C# (the module layer): widgets on a responsive 12-column grid. Derive a <c>sealed</c> class with a
/// parameterless constructor in a module; the generator registers it in the module manifest (no reflection):
/// <code>
/// public sealed class OperationsDashboard : Dashboard
/// {
///     public override string Name =&gt; "Operations";
///     public override void Configure(DashboardBuilder d) =&gt; d
///         .Caption("Operations").RefreshSeconds(60)
///         .Kpi("OpenOrders", "Demo.Order", k =&gt; k.Count().Where(Crit.Eq("Status", "New")).CompareTo("OrderedOn", days: 30))
///         .Chart("ByRegion", "Demo.Order", c =&gt; c.GroupBy("Region").Sum("Total").Kind(ChartKind.Bar))
///         .List("Latest", "Demo.Order", l =&gt; l.Sort("OrderedOn", descending: true).Take(5))
///         .Trend("Temperature", "Demo.MachineReading", "Temperature")
///         .Text("Help", "Numbers are **live**.");
/// }
/// </code>
/// The id is <c>{Module}.{Name}</c>. Widgets read data through the regular query APIs with the caller's permissions; a widget over an
/// entity or member the caller cannot read is trimmed from the meta (never data). Errors (unknown entities, members, views) fail at
/// startup with one exception listing every problem.
/// </summary>
public abstract class Dashboard
{
    /// <summary>The dashboard's name within its module: a C# identifier.</summary>
    public abstract string Name { get; }

    public abstract void Configure(DashboardBuilder dashboard);
}

/// <summary>Widget kinds of a dashboard.</summary>
public enum DashboardWidgetKind : byte { Kpi, Chart, List, Trend, Text }

/// <summary>Chart shapes of a <see cref="DashboardWidgetKind.Chart"/> widget.</summary>
public enum DashboardChartKind : byte { Bar, Line, Pie, Donut }

/// <summary>Aggregate functions of KPI and chart widgets (the list API's aggregates).</summary>
public enum DashboardAggregate : byte { Count, Sum, Avg, Min, Max }

/// <summary>Calendar period of a KPI comparison: the current period so far (today, this week, ...) versus the whole previous one, cut in the
/// viewer's zone with the viewer's week start (relative <c>inPeriod</c> criteria).</summary>
public enum ComparePeriod : byte { None, Day, Week, Month, Quarter, Year }

/// <summary>A widget as recorded by <see cref="DashboardBuilder"/>: strings only; resolved and validated against the model at startup.</summary>
public sealed record DashboardWidgetSpec(string Id, DashboardWidgetKind Kind)
{
    public string? Caption { get; init; }
    /// <summary>Columns of the 12-column grid on wide screens (phones always use the full width).</summary>
    public int Span { get; init; }
    public string? EntityId { get; init; }
    public CriteriaNode? Criteria { get; init; }
    public DashboardAggregate Aggregate { get; init; }
    /// <summary>Aggregated member (sum / avg / min / max); null for counts.</summary>
    public string? Member { get; init; }
    /// <summary>KPI: date / date-time member of the period comparison.</summary>
    public string? CompareMember { get; init; }
    /// <summary>KPI: length of the current and the previous period in days (0 = no rolling comparison).</summary>
    public int CompareDays { get; init; }
    /// <summary>KPI: calendar comparison (this period versus the previous one); <see cref="ComparePeriod.None"/> = rolling days or none.</summary>
    public ComparePeriod ComparePeriod { get; init; }
    /// <summary>KPI: fixed zone (IANA) of the calendar comparison, e.g. the plant's; null = the viewer's zone.</summary>
    public string? CompareTimeZone { get; init; }
    /// <summary>Chart: the grouping member.</summary>
    public string? GroupBy { get; init; }
    public DashboardChartKind ChartKind { get; init; }
    /// <summary>List: named list view (null = the default list view) whose columns are shown.</summary>
    public string? View { get; init; }
    public string? SortMember { get; init; }
    public bool SortDescending { get; init; }
    /// <summary>List: rows; chart: largest number of groups.</summary>
    public int Take { get; init; }
    /// <summary>Trend: the <see cref="TrendChartAttribute"/> name; range preset (<c>24h</c>, ...).</summary>
    public string? TrendChart { get; init; }
    public string? Range { get; init; }
    /// <summary>Trend: bucket (null = auto; <c>productionDay</c> / <c>shift</c> for telemetry with a business zone).</summary>
    public string? Bucket { get; init; }
    /// <summary>Text: Markdown (rendered without raw HTML).</summary>
    public string? Markdown { get; init; }
}

/// <summary>Records one dashboard (<see cref="Dashboard.Configure"/>).</summary>
public sealed class DashboardBuilder
{
    private readonly List<DashboardWidgetSpec> _widgets = [];

    public IReadOnlyList<DashboardWidgetSpec> Widgets => _widgets;
    public string? CaptionText { get; private set; }
    public string? Group { get; private set; } = "Dashboards";
    public int OrderValue { get; private set; }
    public int Refresh { get; private set; }

    public DashboardBuilder Caption(string caption) { CaptionText = caption; return this; }

    /// <summary>Navigation group of the dashboard's entry (default "Dashboards"); null = no navigation entry.</summary>
    public DashboardBuilder NavigationGroup(string? group) { Group = group; return this; }

    /// <summary>Position among the dashboards of the navigation (ascending, then caption).</summary>
    public DashboardBuilder Order(int order) { OrderValue = order; return this; }

    /// <summary>Reloads every widget each <paramref name="seconds"/> (0 = only on live changes; at least 10 otherwise).</summary>
    public DashboardBuilder RefreshSeconds(int seconds) { Refresh = seconds; return this; }

    /// <summary>A KPI tile: an aggregate over an entity (count by default), optionally compared with the previous period.</summary>
    public DashboardBuilder Kpi(string id, string entityId, Action<KpiWidgetBuilder>? configure = null) =>
        Add(Build(new KpiWidgetBuilder(new DashboardWidgetSpec(id, DashboardWidgetKind.Kpi) { EntityId = entityId, Span = 3 }), configure));

    /// <summary>A bar / line / pie chart of an entity's groups (count, or an aggregate of a member, per value of a groupable member).</summary>
    public DashboardBuilder Chart(string id, string entityId, Action<ChartWidgetBuilder> configure) =>
        Add(Build(new ChartWidgetBuilder(new DashboardWidgetSpec(id, DashboardWidgetKind.Chart) { EntityId = entityId, Span = 6, Take = 12 }), configure));

    /// <summary>The top rows of an entity (columns of a list view).</summary>
    public DashboardBuilder List(string id, string entityId, Action<ListWidgetBuilder>? configure = null) =>
        Add(Build(new ListWidgetBuilder(new DashboardWidgetSpec(id, DashboardWidgetKind.List) { EntityId = entityId, Span = 6, Take = 5 }), configure));

    /// <summary>A trend chart (<see cref="TrendChartAttribute"/> <paramref name="chart"/>) of a telemetry entity.</summary>
    public DashboardBuilder Trend(string id, string telemetryEntityId, string chart, string range = "24h", int span = 12, string? caption = null,
        string? bucket = null) =>
        Add(new DashboardWidgetSpec(id, DashboardWidgetKind.Trend)
        {
            EntityId = telemetryEntityId, TrendChart = chart, Range = range, Span = span, Caption = caption, Bucket = bucket,
        });

    /// <summary>A text tile: Markdown without raw HTML (translatable as <c>dashboard:{id}/{widget}.text</c>).</summary>
    public DashboardBuilder Text(string id, string markdown, int span = 6, string? caption = null) =>
        Add(new DashboardWidgetSpec(id, DashboardWidgetKind.Text) { Markdown = markdown, Span = span, Caption = caption });

    private static DashboardWidgetSpec Build<T>(T builder, Action<T>? configure) where T : WidgetBuilder
    {
        configure?.Invoke(builder);
        return builder.Spec;
    }

    private DashboardBuilder Add(DashboardWidgetSpec spec)
    {
        _widgets.RemoveAll(w => w.Id == spec.Id);
        _widgets.Add(spec);
        return this;
    }
}

/// <summary>Options shared by every widget.</summary>
public abstract class WidgetBuilder
{
    private protected WidgetBuilder(DashboardWidgetSpec spec) => Spec = spec;

    internal DashboardWidgetSpec Spec { get; set; }

    private protected void Set(Func<DashboardWidgetSpec, DashboardWidgetSpec> change) => Spec = change(Spec);
}

public sealed class KpiWidgetBuilder : WidgetBuilder
{
    internal KpiWidgetBuilder(DashboardWidgetSpec spec) : base(spec) { }

    public KpiWidgetBuilder Caption(string caption) { Set(s => s with { Caption = caption }); return this; }
    public KpiWidgetBuilder Span(int columns) { Set(s => s with { Span = columns }); return this; }
    public KpiWidgetBuilder Where(CriteriaNode criteria) { Set(s => s with { Criteria = criteria }); return this; }
    public KpiWidgetBuilder Count() { Set(s => s with { Aggregate = DashboardAggregate.Count, Member = null }); return this; }
    public KpiWidgetBuilder Sum(string member) { Set(s => s with { Aggregate = DashboardAggregate.Sum, Member = member }); return this; }
    public KpiWidgetBuilder Avg(string member) { Set(s => s with { Aggregate = DashboardAggregate.Avg, Member = member }); return this; }
    public KpiWidgetBuilder Min(string member) { Set(s => s with { Aggregate = DashboardAggregate.Min, Member = member }); return this; }
    public KpiWidgetBuilder Max(string member) { Set(s => s with { Aggregate = DashboardAggregate.Max, Member = member }); return this; }

    /// <summary>Shows the change against the previous period: the last <paramref name="days"/> days of <paramref name="dateMember"/>
    /// versus the <paramref name="days"/> days before (both on top of the widget's criteria).</summary>
    public KpiWidgetBuilder CompareTo(string dateMember, int days) { Set(s => s with { CompareMember = dateMember, CompareDays = days }); return this; }

    /// <summary>Shows the change against the previous calendar period: <paramref name="dateMember"/> in the current <paramref name="period"/>
    /// (today, this week, this month, ...) versus the previous one, cut in the viewer's zone and week start — or in
    /// <paramref name="timeZone"/> (IANA) when given, so every viewer sees the same days.</summary>
    public KpiWidgetBuilder CompareTo(string dateMember, ComparePeriod period, string? timeZone = null)
    {
        Set(s => s with { CompareMember = dateMember, ComparePeriod = period, CompareTimeZone = timeZone });
        return this;
    }
}

public sealed class ChartWidgetBuilder : WidgetBuilder
{
    internal ChartWidgetBuilder(DashboardWidgetSpec spec) : base(spec) { }

    public ChartWidgetBuilder Caption(string caption) { Set(s => s with { Caption = caption }); return this; }
    public ChartWidgetBuilder Span(int columns) { Set(s => s with { Span = columns }); return this; }
    public ChartWidgetBuilder Where(CriteriaNode criteria) { Set(s => s with { Criteria = criteria }); return this; }
    public ChartWidgetBuilder GroupBy(string member) { Set(s => s with { GroupBy = member }); return this; }
    public ChartWidgetBuilder Kind(DashboardChartKind kind) { Set(s => s with { ChartKind = kind }); return this; }
    public ChartWidgetBuilder Count() { Set(s => s with { Aggregate = DashboardAggregate.Count, Member = null }); return this; }
    public ChartWidgetBuilder Sum(string member) { Set(s => s with { Aggregate = DashboardAggregate.Sum, Member = member }); return this; }
    public ChartWidgetBuilder Avg(string member) { Set(s => s with { Aggregate = DashboardAggregate.Avg, Member = member }); return this; }
    /// <summary>Largest number of groups shown (1..50, default 12).</summary>
    public ChartWidgetBuilder Top(int groups) { Set(s => s with { Take = groups }); return this; }
}

public sealed class ListWidgetBuilder : WidgetBuilder
{
    internal ListWidgetBuilder(DashboardWidgetSpec spec) : base(spec) { }

    public ListWidgetBuilder Caption(string caption) { Set(s => s with { Caption = caption }); return this; }
    public ListWidgetBuilder Span(int columns) { Set(s => s with { Span = columns }); return this; }
    public ListWidgetBuilder Where(CriteriaNode criteria) { Set(s => s with { Criteria = criteria }); return this; }
    /// <summary>The named list view whose columns are shown (default: the entity's default list view).</summary>
    public ListWidgetBuilder View(string name) { Set(s => s with { View = name }); return this; }
    public ListWidgetBuilder Sort(string member, bool descending = false) { Set(s => s with { SortMember = member, SortDescending = descending }); return this; }
    /// <summary>Rows shown (1..50, default 5).</summary>
    public ListWidgetBuilder Take(int rows) { Set(s => s with { Take = rows }); return this; }
}
