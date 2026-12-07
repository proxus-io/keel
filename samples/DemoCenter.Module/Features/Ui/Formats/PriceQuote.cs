using System.ComponentModel.DataAnnotations;
using Keel;

namespace DemoCenter.Module;

#region demo:entity
/// <summary>
/// Supplier quotes in several currencies: <c>Amount</c> is shown in each row's own currency (<c>[Currency]</c>), <c>Fee</c> in the
/// organization's default currency (setting <c>money.currency</c>), and the weight and storage temperature follow the user's unit
/// system (<c>ui.unitSystem</c>: imperial users see lb and °F; the stored values stay kg and °C).
/// </summary>
[Entity(DisplayMember = nameof(Item), NavigationGroup = "Ui")]
public sealed partial class PriceQuote
{
    public Guid Id { get; set; }

    [Required, StringLength(60)]
    public string Item { get; set; } = "";

    /// <summary>ISO 4217 code of the row (EUR, USD, TRY, JPY).</summary>
    [Required, StringLength(3)]
    public string CurrencyCode { get; set; } = "EUR";

    [Currency(nameof(CurrencyCode))]
    public decimal Amount { get; set; }

    [Member(Format = "currency")]
    public decimal Fee { get; set; }

    [Member(Unit = "kg", Ucum = "kg", ConvertUnits = true)]
    public double Weight { get; set; }

    [Member(Unit = "°C", Ucum = "Cel", ConvertUnits = true)]
    public double StorageTemperature { get; set; }
}
#endregion
