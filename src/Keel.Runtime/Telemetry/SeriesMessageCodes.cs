namespace Keel.Runtime.I18n;

/// <summary>Texts of time-series properties with their English and Turkish templates.</summary>
public static class SeriesMessageCodes
{
    /// <summary>Caption of the default <c>tab:Series</c> on detail views of entities with time series.</summary>
    public const string Tab = "keel.view.series";

    public static IReadOnlyDictionary<string, string> English { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Tab] = "Series",
    };

    public static IReadOnlyDictionary<string, string> Turkish { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Tab] = "Seriler",
    };
}
