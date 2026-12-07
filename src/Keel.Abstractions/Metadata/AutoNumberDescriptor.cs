namespace Keel.Metadata;

/// <summary>
/// Numbering of an <see cref="AutoNumberAttribute"/> member (generated; never built by reflection). The pattern was validated by the
/// generator (KEEL032); the runtime parses it once (<c>Keel.Runtime.Numbering.AutoNumberPattern</c>).
/// </summary>
public sealed class AutoNumberDescriptor
{
    /// <summary>The format of a string member (e.g. <c>PO-{yyyy}-{0000}</c>); null for integer members.</summary>
    public string? Pattern { get; init; }

    /// <summary>Explicit counter scope template (date tokens and literals); null = the pattern without its counter.</summary>
    public string? Scope { get; init; }

    public AutoNumberWhen When { get; init; }

    /// <summary>The state-machine transition that assigns the number (<see cref="AutoNumberWhen.OnTransition"/> only).</summary>
    public string? Transition { get; init; }

    /// <summary>
    /// Stores the assigned value in an object of the entity (generated assignment: a <see cref="string"/> for string members, a
    /// <see cref="long"/> for integer members). Used by the session only.
    /// </summary>
    public required Action<object, object> Assign { get; init; }
}
