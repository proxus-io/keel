namespace Keel;

/// <summary>Where an <see cref="AppearanceAttribute"/> rule applies.</summary>
[Flags]
public enum AppearanceContext : byte
{
    ListView = 1,
    DetailView = 2,
    Any = ListView | DetailView,
}

/// <summary>
/// Conditional Appearance (XAF): restyles, hides or disables UI items of objects that match <see cref="Criteria"/>, evaluated by the
/// client on row/form values. <b>UI only — NOT a security mechanism</b>: the server does not enforce <see cref="Visible"/> or
/// <see cref="Enabled"/>; a PATCH of a "disabled" member still succeeds when permissions allow it. Use object/member permissions or
/// <see cref="RuleCriteriaAttribute"/> to restrict data. Only named arguments that are set count as effects.
/// <code>
/// [Appearance("LowStock", Criteria = """{"field":"Stock","op":"lt","value":10}""", TargetItems = "Stock", BackColor = "red.light", Bold = true)]
/// </code>
/// Rules whose criteria use a member the caller cannot read are not sent to that caller (the effect would reveal the value).
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property, AllowMultiple = true, Inherited = false)]
public sealed class AppearanceAttribute(string name) : Attribute
{
    /// <summary>Stable rule id: <c>{EntityId}.Appearance.{Name}</c>.</summary>
    public string Name { get; } = name;
    /// <summary>Criteria JSON (wire format) over the entity's own persistent members; null = always.</summary>
    public string? Criteria { get; set; }
    /// <summary>Class: <c>*</c> (default: the whole row/form) or <c>"Price;Stock;Movements"</c>. Property: default = that property.</summary>
    public string? TargetItems { get; set; }
    public AppearanceContext Context { get; set; } = AppearanceContext.Any;
    /// <summary>Rules apply in ascending priority (then declaration order); for each effect the last matching rule wins.</summary>
    public int Priority { get; set; }
    /// <summary>False hides the targets.</summary>
    public bool Visible { get; set; } = true;
    /// <summary>False shows the target editors read-only.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>A theme color token (<c>red.1</c>; <c>red.light</c> is theme-aware: readable in light and dark schemes) or <c>#hex</c>.</summary>
    public string? BackColor { get; set; }
    public string? FontColor { get; set; }
    public bool Bold { get; set; }
    public bool Italic { get; set; }
    public bool Strikethrough { get; set; }
}
