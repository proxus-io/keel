namespace Keel;

/// <summary>When an <see cref="AutoNumberAttribute"/> member gets its number.</summary>
public enum AutoNumberWhen
{
    /// <summary>When a new object is committed (the default).</summary>
    OnCreate = 0,
    /// <summary>When the state-machine transition named by <see cref="AutoNumberAttribute.Transition"/> is committed (the member
    /// must be nullable: it stays null until then).</summary>
    OnTransition = 1,
}

/// <summary>
/// A document number assigned by the server in the commit transaction from a per-tenant counter (<c>keel.number_sequence</c>, row-locking
/// upsert: gapless and unique under concurrency; a rolled-back commit consumes no number). The member is owned by the numbering: clients
/// cannot set it (403 <c>keel.forbidden.autoNumber</c>), trusted entity logic and system sessions may pre-set it (a non-empty value is
/// kept). Pattern tokens (string members): <c>{yyyy}</c> <c>{yy}</c> <c>{MM}</c> <c>{dd}</c> (the session time in
/// <c>Keel:Numbering:TimeZone</c> or the tenant's zone), exactly one counter <c>{0}</c> / <c>{0000}</c> (zero-padded to the number of
/// zeros), literal text, <c>{{</c> / <c>}}</c> for braces. The counter restarts per scope: the pattern without its counter
/// (<c>"PO-{yyyy}-{0000}"</c> restarts every year) unless <see cref="Scope"/> is set. Integer members (int, long) take no pattern.
/// </summary>
/// <example><code>[AutoNumber("PO-{yyyy}-{0000}")] public string Number { get; set; } = "";</code></example>
[AttributeUsage(AttributeTargets.Property, Inherited = false)]
public sealed class AutoNumberAttribute(string? pattern = null) : Attribute
{
    /// <summary>The format (string members; required there). Null for integer members.</summary>
    public string? Pattern { get; } = pattern;

    /// <summary>
    /// Explicit counter scope with the same date tokens and no counter, e.g. <c>"{yyyy}"</c> (a yearly reset of an integer member) or
    /// <c>""</c> (one counter that never restarts). Null: the pattern without its counter.
    /// </summary>
    public string? Scope { get; set; }

    /// <summary>When the number is assigned (default <see cref="AutoNumberWhen.OnCreate"/>).</summary>
    public AutoNumberWhen When { get; set; }

    /// <summary>The transition name (of the entity's state machine) for <see cref="AutoNumberWhen.OnTransition"/>, e.g. <c>"Approve"</c>.</summary>
    public string? Transition { get; set; }
}
