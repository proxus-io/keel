using System.ComponentModel.DataAnnotations;
using Keel;

namespace DemoCenter.Module;

public enum InstrumentSize
{
    Small = 0,
    Medium = 1,
    Large = 2,
}

public enum InstrumentSignal
{
    Analog = 0,
    Hart = 1,
    Fieldbus = 2,
}

public enum InstrumentKind
{
    Pressure = 0,
    Temperature = 1,
    Flow = 2,
    Level = 3,
}

#region demo:entity
/// <summary>
/// One member per editor variant: no UI code, the editors follow the member type and three attribute options
/// (<c>Unit</c>, <c>Format</c>, <c>EditorAlias</c>). Dates and numbers are shown in the user's locale.
/// </summary>
[Entity(DisplayMember = nameof(Tag), NavigationGroup = "Ui")]
public sealed partial class Instrument
{
    public Guid Id { get; set; }

    [Required, StringLength(40)]
    public string Tag { get; set; } = "";

    #region demo:booleans
    /// <summary>Non-nullable: a switch.</summary>
    public bool Active { get; set; } = true;

    /// <summary>Nullable: Yes / No / (empty), so "not checked yet" is not shown as No.</summary>
    public bool? Calibrated { get; set; }
    #endregion

    #region demo:numbers
    /// <summary>Unit suffix (also in list cells and the history).</summary>
    [Range(-50, 250)]
    [Member(Unit = "°C")]
    public double MaxTemperature { get; set; }

    /// <summary>Spin buttons (arrow keys step by 1) with a unit.</summary>
    [Range(0, 400)]
    [Member(Unit = "bar", EditorAlias = "spin")]
    public int MaxPressure { get; set; }

    /// <summary>A percentage: 25 is shown as 25% ("%25" in Turkish).</summary>
    [Range(0, 100)]
    [Member(Format = "percent")]
    public decimal Load { get; set; }

    /// <summary>A currency amount with the locale's separators and sign position.</summary>
    [Range(0, 1_000_000)]
    [Member(Format = "currency:EUR")]
    public decimal Price { get; set; }
    #endregion

    #region demo:enums
    /// <summary>Small enum as a segmented control.</summary>
    [Member(EditorAlias = "segmented")]
    public InstrumentSize Size { get; set; }

    /// <summary>Radio buttons; nullable, so there is an (empty) choice.</summary>
    [Member(EditorAlias = "radio")]
    public InstrumentSignal? Signal { get; set; }

    /// <summary>The default: a select.</summary>
    public InstrumentKind Kind { get; set; }
    #endregion

    #region demo:dates
    /// <summary>Typed or picked in the locale's numeric format (15.03.2026 in Turkish, 03/15/2026 in English).</summary>
    public DateOnly InstalledOn { get; set; }

    /// <summary>Date and time in the locale's format and clock; stored as an instant.</summary>
    public DateTimeOffset? NextCalibrationAt { get; set; }
    #endregion

    #region demo:aliases
    [StringLength(7)]
    [Member(EditorAlias = "color")]
    public string? Color { get; set; }

    [Range(0, 5)]
    [Member(EditorAlias = "rating")]
    public int Rating { get; set; }

    /// <summary>Masked with a show / hide toggle; [Sensitive] keeps it out of exports and the audit values.</summary>
    [StringLength(32)]
    [Sensitive]
    [Member(EditorAlias = "password")]
    public string? AccessCode { get; set; }
    #endregion
}
#endregion
