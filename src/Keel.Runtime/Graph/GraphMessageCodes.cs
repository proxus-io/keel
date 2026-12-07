namespace Keel.Runtime.I18n;

/// <summary>Texts of the knowledge graph with their English and Turkish templates.</summary>
public static class GraphMessageCodes
{
    /// <summary>Caption of the default <c>tab:Relations</c> on detail views of entities that take part in declared relations.</summary>
    public const string Tab = "keel.view.relations";

    public static IReadOnlyDictionary<string, string> English { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Tab] = "Relations",
    };

    public static IReadOnlyDictionary<string, string> Turkish { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Tab] = "İlişkiler",
    };
}
