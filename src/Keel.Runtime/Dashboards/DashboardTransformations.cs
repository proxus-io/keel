namespace Keel.Runtime.Dashboards;

/// <summary>
/// A client-side transformation of a widget (doc.ts <c>Transformation</c>, discriminated by <c>kind</c>), applied in order by the browser to
/// the frames of the visible queries. <see cref="Ref"/> restricts it to one query's frame (not for <c>join</c> / <c>reduce</c>, which merge all
/// frames); <see cref="Disabled"/> ones are skipped. The server stores and checks them (limits, refs, row expressions), never runs them.
/// </summary>
public abstract record WidgetTransformation
{
    /// <summary>The <c>kind</c> discriminator (calculateField, filterRows, organize, sortBy, limit, groupBy, join, reduce, pivot).</summary>
    public abstract string Kind { get; }
    public string? Ref { get; init; }
    public bool? Disabled { get; init; }
}

/// <summary>A new field per row from a row expression.</summary>
public sealed record CalculateFieldTransformation : WidgetTransformation
{
    public override string Kind => "calculateField";
    public required string Expression { get; init; }
    public required string Alias { get; init; }
    public string? Unit { get; init; }
    /// <summary>Keep only the time / label fields and the new one.</summary>
    public bool? Replace { get; init; }
}

/// <summary>Keeps the rows where the row expression is true.</summary>
public sealed record FilterRowsTransformation : WidgetTransformation
{
    public override string Kind => "filterRows";
    public required string Expression { get; init; }
}

/// <summary>Hides, renames (field → display name) and orders fields.</summary>
public sealed record OrganizeTransformation : WidgetTransformation
{
    public override string Kind => "organize";
    public IReadOnlyList<string>? Exclude { get; init; }
    public IReadOnlyList<KeyValuePair<string, LocalText>>? Rename { get; init; }
    public IReadOnlyList<string>? Order { get; init; }
}

public sealed record SortByTransformation : WidgetTransformation
{
    public override string Kind => "sortBy";
    public required string Field { get; init; }
    public bool? Desc { get; init; }
}

public sealed record LimitTransformation : WidgetTransformation
{
    public override string Kind => "limit";
    public required int Count { get; init; }
}

/// <summary>An aggregate of a groupBy transformation (<c>fn</c>: count, sum, avg, min, max, first, last).</summary>
public sealed record TransformAggregate(string Field, string Fn);

public sealed record GroupByTransformation : WidgetTransformation
{
    public override string Kind => "groupBy";
    public required IReadOnlyList<string> By { get; init; }
    public required IReadOnlyList<TransformAggregate> Aggregates { get; init; }
}

/// <summary>Joins all frames on a field (default: the time field); mode inner or outer (default).</summary>
public sealed record JoinTransformation : WidgetTransformation
{
    public override string Kind => "join";
    public string? On { get; init; }
    public string? Mode { get; init; }
}

/// <summary>Every numeric field / series of all frames becomes one row with one field per calc.</summary>
public sealed record ReduceTransformation : WidgetTransformation
{
    public override string Kind => "reduce";
    public required IReadOnlyList<string> Calcs { get; init; }
}

/// <summary>Row × column matrix of <see cref="Value"/> aggregated by <see cref="Fn"/> (default sum).</summary>
public sealed record PivotTransformation : WidgetTransformation
{
    public override string Kind => "pivot";
    public required string Row { get; init; }
    public required string Column { get; init; }
    public required string Value { get; init; }
    public string? Fn { get; init; }
}
