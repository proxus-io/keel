using Keel.Runtime.Query;

namespace Keel.Runtime.Telemetry;

public sealed partial class SeriesResultWriter
{
    /// <summary>Row counts per bucket of the unsplit series (empty when the plan is split or no series exists).</summary>
    public ReadOnlySpan<long> Counts => !_split && _series.Count == 1 ? _series[0].Counts : [];

    /// <summary>Values per bucket of spec <paramref name="spec"/> of the unsplit series (null = no rows or no value).</summary>
    public ReadOnlySpan<TypedValue?> ValuesOf(int spec) => !_split && _series.Count == 1 ? _series[0].Values[spec] : [];
}
