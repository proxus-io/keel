using System.ComponentModel.DataAnnotations;
using Keel;
using Keel.Views;

namespace DemoCenter.Module;

#region demo:geography
/// <summary>Master data of the dependent lookup demo.</summary>
[Entity(DisplayMember = nameof(Name), NavigationGroup = "Model")]
[Collection<City>(nameof(City.CountryId), Name = "Cities")]
public sealed partial class Country
{
    public Guid Id { get; set; }

    [Required, StringLength(80)]
    public string Name { get; set; } = "";

    [StringLength(2)]
    public string Code { get; set; } = "";
}

/// <summary>A city of a <see cref="Country"/>. Its lookup view (below) lists three columns: the multi-column dropdown shows them.</summary>
[Entity(DisplayMember = nameof(Name), NavigationGroup = "Model")]
public sealed partial class City
{
    public Guid Id { get; set; }

    [Required, StringLength(80)]
    public string Name { get; set; } = "";

    [Reference<Country>]
    public Guid CountryId { get; set; }

    [Range(0, 100_000_000)]
    public int Population { get; set; }
}
#endregion

#region demo:publisher
/// <summary>
/// Dependent (cascading) lookup: <see cref="CityId"/> offers only the cities of the selected <see cref="CountryId"/>. The server computes
/// the candidates and rejects a city of another country on every save — changing the country clears the city in the form.
/// </summary>
[Entity(DisplayMember = nameof(Name), NavigationGroup = "Model")]
public sealed partial class Publisher
{
    public Guid Id { get; set; }

    [Required, StringLength(120)]
    public string Name { get; set; } = "";

    [Reference<Country>]
    public Guid? CountryId { get; set; }

    [Reference<City>(DataSourceCriteria = """{"field":"CountryId","op":"eq","var":"this.CountryId"}""")]
    public Guid? CityId { get; set; }
}
#endregion

#region demo:lookup-view
/// <summary>The City lookup view: dropdown and popup columns (the first three show in the dropdown).</summary>
public sealed class CityViews : EntityViews<City>
{
    public override void Configure(ViewsBuilder v) =>
        v.Lookup(l => l.Columns(City.Fields.Name, City.Fields.CountryId, City.Fields.Population).SortBy(City.Fields.Name));
}
#endregion
