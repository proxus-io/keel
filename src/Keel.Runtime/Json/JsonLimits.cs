namespace Keel.Runtime.Json;

/// <summary>Hard limits for client-supplied criteria and query JSON. Violations raise <see cref="CriteriaFormatException"/>.</summary>
public static class JsonLimits
{
    /// <summary>Maximum nesting of criteria nodes (and/or/not).</summary>
    public const int MaxDepth = 32;
    /// <summary>Maximum number of criteria nodes in one tree.</summary>
    public const int MaxNodes = 1000;
    /// <summary>Maximum number of values of one <c>in</c> operator.</summary>
    public const int MaxInValues = 1000;
    /// <summary>Maximum length (UTF-16 chars) of any string (field names, values, cursors).</summary>
    public const int MaxStringLength = 4096;
    /// <summary>Maximum length of a JSON number literal.</summary>
    public const int MaxNumberLength = 128;
    public const int MaxSortSpecs = 16;
    public const int MaxSelect = 256;
    public const int MaxAggregates = 32;

    /// <summary>Reader options for standalone parsing: JSON depth allows <see cref="MaxDepth"/> criteria levels (object + array per level).</summary>
    public static System.Text.Json.JsonReaderOptions ReaderOptions => new() { MaxDepth = MaxDepth * 2 + 8 };
}
