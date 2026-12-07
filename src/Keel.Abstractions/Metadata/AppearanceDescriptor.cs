namespace Keel.Metadata;

/// <summary>Compile-time description of an <see cref="AppearanceAttribute"/> rule. Null effects are not set.</summary>
public sealed class AppearanceRuleDescriptor
{
    /// <summary>Stable id: <c>{Module}.{Entity}.Appearance.{Name}</c>.</summary>
    public required string Id { get; init; }
    public required string Name { get; init; }
    /// <summary>Criteria JSON (wire format); null = always.</summary>
    public string? Criteria { get; init; }
    /// <summary>Member, calculated member or collection names; <c>*</c> = the whole row/form.</summary>
    public required IReadOnlyList<string> Targets { get; init; }
    public AppearanceContext Context { get; init; } = AppearanceContext.Any;
    public int Priority { get; init; }
    public bool? Visible { get; init; }
    public bool? Enabled { get; init; }
    public string? BackColor { get; init; }
    public string? FontColor { get; init; }
    public bool? Bold { get; init; }
    public bool? Italic { get; init; }
    public bool? Strikethrough { get; init; }

    public override string ToString() => Id;
}
