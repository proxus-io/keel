namespace Keel.Metadata;

/// <summary>
/// A tree entity (<see cref="HierarchyAttribute"/>; generated, never built by reflection): the parent reference member and the depth limit.
/// The materialized path lives in the hidden column <see cref="PathColumn"/> (never a model member, never sent to clients).
/// </summary>
public sealed class HierarchyDescriptor
{
    /// <summary>Hidden <c>text COLLATE "C"</c> column holding <c>/{root}/{..}/{self}/</c> (32 lowercase hex digits per id).</summary>
    public const string PathColumn = "tree_path";

    /// <summary>Characters per path segment: 32 hex digits and the trailing slash.</summary>
    public const int SegmentLength = 33;

    /// <summary>Index of the parent reference member in <see cref="EntityDescriptor.Members"/>.</summary>
    public required int ParentIndex { get; init; }

    /// <summary>Maximum number of levels (a root is level 1).</summary>
    public int MaxDepth { get; init; } = HierarchyAttribute.DefaultMaxDepth;
}
