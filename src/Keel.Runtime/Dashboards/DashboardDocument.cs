namespace Keel.Runtime.Dashboards;

/// <summary>
/// A runtime dashboard document (<c>"schema":"keel.dashboard/v1"</c>), the C# mirror of <c>web/packages/keel-react/src/dashboards/model/doc.ts</c>.
/// Read and written by <see cref="DashboardJson"/> (strict, lossless: omitted optional values stay omitted; widget <c>options</c> and
/// criteria are kept as canonical raw JSON); limits and structure are checked by <see cref="DashboardRules"/>, model references and
/// permissions by <see cref="DashboardValidator"/>. The document never carries data or credentials: every widget query runs as the viewer.
/// </summary>
public sealed record DashboardDocument
{
    public const string Schema = "keel.dashboard/v1";

    public required LocalText Title { get; init; }
    public LocalText? Description { get; init; }
    public IReadOnlyList<string>? Tags { get; init; }
    public string? Folder { get; init; }
    public required DashboardTime Time { get; init; }
    public IReadOnlyList<DashboardVariable>? Variables { get; init; }
    /// <summary>Widgets by id, in document order.</summary>
    public required IReadOnlyList<KeyValuePair<string, DashboardWidget>> Elements { get; init; }
    public required IReadOnlyList<DashboardSection> Sections { get; init; }
    /// <summary>Context entity of a context dashboard (the object is bound to the variable <c>this</c>).</summary>
    public string? ContextEntity { get; init; }
    public IReadOnlyList<DashboardLink>? Links { get; init; }
    public DashboardKiosk? Kiosk { get; init; }

    public DashboardWidget? Find(string element)
    {
        foreach (var (id, widget) in Elements)
            if (string.Equals(id, element, StringComparison.Ordinal)) return widget;
        return null;
    }
}

/// <summary>Text in one or more languages: a plain string, or language tag → text (resolved: exact tag, language, <c>en</c>, first).</summary>
public sealed record LocalText
{
    public string? Plain { get; init; }
    public IReadOnlyList<KeyValuePair<string, string>>? ByLanguage { get; init; }

    public static LocalText Of(string text) => new() { Plain = text };

    /// <summary>The text for <paramref name="locale"/> (e.g. <c>tr-TR</c>): exact tag, its language, <c>en</c>, then the first entry.</summary>
    public string Resolve(string? locale)
    {
        if (Plain is not null) return Plain;
        var entries = ByLanguage ?? [];
        if (entries.Count == 0) return "";
        if (locale is { Length: > 0 })
        {
            foreach (var (tag, text) in entries)
                if (string.Equals(tag, locale, StringComparison.OrdinalIgnoreCase)) return text;
            var dash = locale.IndexOf('-', StringComparison.Ordinal);
            var language = dash > 0 ? locale[..dash] : locale;
            foreach (var (tag, text) in entries)
                if (string.Equals(tag, language, StringComparison.OrdinalIgnoreCase)) return text;
        }
        foreach (var (tag, text) in entries)
            if (string.Equals(tag, "en", StringComparison.OrdinalIgnoreCase)) return text;
        return entries[0].Value;
    }

    /// <summary>The default text (English, else the first entry): the stored <c>title</c> column used for listing and search.</summary>
    public string Default => Resolve(null);
}

public sealed record DashboardTime
{
    public required string From { get; init; }
    public string? To { get; init; }
    public string? Zone { get; init; }
    public int? Refresh { get; init; }
    public IReadOnlyList<string>? QuickRanges { get; init; }
    public bool? Editable { get; init; }
}

/// <summary>A variable: <see cref="ObjectVariable"/>, <see cref="ChoiceVariable"/> or <see cref="TextVariable"/>.</summary>
public abstract record DashboardVariable
{
    public required string Name { get; init; }
    public LocalText? Label { get; init; }
    public bool? Hidden { get; init; }
}

/// <summary>Objects of an entity the viewer can read.</summary>
public sealed record ObjectVariable : DashboardVariable
{
    public required string Entity { get; init; }
    /// <summary>Canonical JSON of a dashboard criteria (may contain <c>{"field","op","param"}</c> nodes).</summary>
    public string? Filter { get; init; }
    public string? Parent { get; init; }
    public string? ParentMember { get; init; }
    public bool? Multi { get; init; }
    public bool? IncludeAll { get; init; }
    /// <summary>Default ids, or <see cref="DefaultToken"/> <c>all</c> / <c>first</c>.</summary>
    public IReadOnlyList<string>? Default { get; init; }
    public string? DefaultToken { get; init; }
}

public sealed record ChoiceVariable : DashboardVariable
{
    public required IReadOnlyList<ChoiceOption> Options { get; init; }
    public bool? Multi { get; init; }
    public IReadOnlyList<string>? Default { get; init; }
}

public sealed record ChoiceOption(string Value, LocalText? Label);

public sealed record TextVariable : DashboardVariable
{
    public string? Default { get; init; }
}

public sealed record DashboardSection
{
    public required string Id { get; init; }
    public LocalText? Title { get; init; }
    public bool? Collapsed { get; init; }
    public required IReadOnlyList<GridItem> Items { get; init; }
}

/// <summary>A widget's cell on the 24-column grid (rows of 30 px).</summary>
public sealed record GridItem(string Element, int X, int Y, int W, int H);

public sealed record DashboardLink
{
    public required LocalText Title { get; init; }
    public required string Target { get; init; }
    public bool? KeepTime { get; init; }
    public bool? KeepVariables { get; init; }
}

public sealed record DashboardKiosk(string? Density, string? Theme);

public sealed record DashboardWidget
{
    /// <summary>A v1 type (<see cref="DashboardRules.KnownTypes"/>) or the type of a custom widget registered by the application.</summary>
    public required string Type { get; init; }
    public LocalText? Title { get; init; }
    public LocalText? Description { get; init; }
    public IReadOnlyList<WidgetQuery>? Queries { get; init; }
    public WidgetTime? Time { get; init; }
    public FieldConfig? FieldConfig { get; init; }
    /// <summary>Canonical JSON object of the type-specific options (validated loosely: an object of at most 16 KB).</summary>
    public string? Options { get; init; }
    public IReadOnlyList<DashboardLink>? Links { get; init; }
    public bool? CrossFilter { get; init; }
    /// <summary>Client-side transformations applied in order to the frames of the visible queries (at most <see cref="DashboardRules.MaxTransformations"/>).</summary>
    public IReadOnlyList<WidgetTransformation>? Transformations { get; init; }
}

public sealed record WidgetTime(string From, string? To, string? Zone, bool? HideTime);

/// <summary>One query of a widget (executed by <c>POST /api/dashboards/query</c> as the viewer).</summary>
public abstract record WidgetQuery
{
    public required string Ref { get; init; }
    public bool? Hidden { get; init; }
    /// <summary>The queried entity (null only for alarm queries over every entity).</summary>
    public abstract string? EntityId { get; }
}

/// <summary>Live streaming of a query: <c>last</c> or <c>window</c>, at most <see cref="MaxHz"/> updates per second.</summary>
public sealed record LiveSpec(string Mode, double? MaxHz);

public sealed record SeriesSpec(string Field, string Fn);

/// <summary>Literal ids, or the values of a variable (<c>{"param":"name"}</c>).</summary>
public sealed record IdsRef(IReadOnlyList<string>? Ids, string? Param);

public sealed record EntityQuery : WidgetQuery
{
    public required string Entity { get; init; }
    public override string? EntityId => Entity;
    public string? Filter { get; init; }
    public string? TimeField { get; init; }
    public string? GroupBy { get; init; }
    public IReadOnlyList<QueryAggregate>? Aggregates { get; init; }
    public IReadOnlyList<string>? Select { get; init; }
    public IReadOnlyList<QuerySort>? Sort { get; init; }
    public int? Take { get; init; }
    public bool? Compare { get; init; }
}

public sealed record QueryAggregate(string? Field, string Fn);

public sealed record QuerySort(string Field, bool? Desc);

public sealed record TelemetryQuery : WidgetQuery
{
    public required string Entity { get; init; }
    public override string? EntityId => Entity;
    public string? Filter { get; init; }
    public required IReadOnlyList<SeriesSpec> Series { get; init; }
    public string? SplitBy { get; init; }
    public int? Top { get; init; }
    public string? Bucket { get; init; }
    public LiveSpec? Live { get; init; }
}

public sealed record LatestQuery : WidgetQuery
{
    public required string Entity { get; init; }
    public override string? EntityId => Entity;
    public required IdsRef Ids { get; init; }
    public IReadOnlyList<string>? Series { get; init; }
    public string? Within { get; init; }
    public LiveSpec? Live { get; init; }
}

public sealed record ObjectSeriesQuery : WidgetQuery
{
    public required string Entity { get; init; }
    public override string? EntityId => Entity;
    /// <summary>One literal id (<see cref="IdsRef.Ids"/> has one entry) or a variable.</summary>
    public required IdsRef Id { get; init; }
    public required IReadOnlyList<SeriesSpec> Series { get; init; }
    public string? Bucket { get; init; }
    public LiveSpec? Live { get; init; }
}

public sealed record AlarmQuery : WidgetQuery
{
    public string? State { get; init; }
    public string? MinSeverity { get; init; }
    public string? Entity { get; init; }
    public override string? EntityId => Entity;
    public IdsRef? Ids { get; init; }
    public int? Take { get; init; }
}

/// <summary>
/// Math over the other queries of the widget (<c>$A / $B * 100</c>), evaluated in the browser and never sent to the query endpoint. The
/// expression is checked at save with <see cref="Expressions.DashboardExpression"/> (refs of the same widget, no cycles).
/// </summary>
public sealed record ExpressionQuery : WidgetQuery
{
    public required string Expression { get; init; }
    /// <summary>Display name of the result field(s) (default: the ref).</summary>
    public LocalText? Name { get; init; }
    public string? Unit { get; init; }
    public override string? EntityId => null;
}

public sealed record FieldConfig(FieldDefaults? Defaults, IReadOnlyList<FieldOverride>? Overrides);

public sealed record FieldOverride(FieldMatch Match, FieldDefaults Set);

public sealed record FieldMatch(string? Ref, string? Field, string? Series);

public sealed record FieldDefaults
{
    public LocalText? DisplayName { get; init; }
    public string? Unit { get; init; }
    public int? Decimals { get; init; }
    public double? Min { get; init; }
    public double? Max { get; init; }
    public IReadOnlyList<Threshold>? Thresholds { get; init; }
    public string? ThresholdsStyle { get; init; }
    public IReadOnlyList<ValueMapping>? Mappings { get; init; }
    public ColorSpec? Color { get; init; }
    public string? NoValue { get; init; }
    /// <summary>Time series y axis of the field: <c>left</c>, <c>right</c> or <c>hidden</c> (null = automatic, one axis per unit).</summary>
    public string? AxisPlacement { get; init; }
    /// <summary>The y axis shows at least down to this value (extends when the data goes lower).</summary>
    public double? AxisSoftMin { get; init; }
    /// <summary>The y axis shows at least up to this value (extends when the data goes higher).</summary>
    public double? AxisSoftMax { get; init; }
}

/// <summary>A threshold step (<see cref="Value"/> null = the base step).</summary>
public sealed record Threshold(double? Value, string Color);

/// <summary>A value mapping: <c>value</c> (<see cref="Value"/>) or <c>range</c> (<see cref="From"/> .. <see cref="To"/>).</summary>
public sealed record ValueMapping(string Type, string? Value, double? From, double? To, LocalText? Text, string? Color);

public sealed record ColorSpec(string Mode, string? Fixed);
