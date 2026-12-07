namespace Keel.Metadata;

/// <summary>
/// A Kanban board of an entity (<see cref="KanbanAttribute"/>; generated, never built by reflection). Member references are indexes into
/// <see cref="EntityDescriptor.Members"/>; what a caller sees of a board is trimmed by its permissions.
/// </summary>
public sealed class KanbanDescriptor
{
    public required string Name { get; init; }
    /// <summary>Declared caption; null = the (translated) caption of the grouping member.</summary>
    public string? Caption { get; init; }
    /// <summary>The grouping enum member (index).</summary>
    public required int Member { get; init; }
    /// <summary>Card members (indexes), in declaration order.</summary>
    public IReadOnlyList<int> CardMembers { get; init; } = [];
    /// <summary>WIP limits per enum value (columns without a limit are absent).</summary>
    public IReadOnlyList<KanbanWipLimit> WipLimits { get; init; } = [];
    public bool Default { get; init; }
}

/// <summary>The work-in-progress limit of one column (enum value).</summary>
public sealed record KanbanWipLimit(long Value, int Limit);
