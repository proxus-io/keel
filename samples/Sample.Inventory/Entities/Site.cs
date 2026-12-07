using System.ComponentModel.DataAnnotations;
using Keel;

namespace Sample.Inventory;

/// <summary>A country (master data of the dependent lookup demo: <see cref="Site.CityId"/>).</summary>
[Entity(DisplayMember = nameof(Name), NavigationGroup = "Master data")]
[Collection<City>(nameof(City.CountryId), Name = "Cities")]
public sealed partial class Country
{
    public Guid Id { get; set; }

    [StringLength(100)]
    public string Name { get; set; } = "";

    /// <summary>ISO 3166-1 alpha-2 code.</summary>
    [StringLength(2)]
    public string Code { get; set; } = "";
}

/// <summary>A city of a <see cref="Country"/>.</summary>
[Entity(DisplayMember = nameof(Name), NavigationGroup = "Master data")]
public sealed partial class City
{
    public Guid Id { get; set; }

    [StringLength(100)]
    public string Name { get; set; } = "";

    [Reference<Country>]
    public Guid CountryId { get; set; }

    public int? Population { get; set; }
}

/// <summary>
/// A production or storage site with a dependent (cascading) lookup: <see cref="CityId"/> offers only cities of the selected
/// <see cref="CountryId"/>, and the server rejects a city of another country on every save.
/// </summary>
[Entity(DisplayMember = nameof(Name), NavigationGroup = "Master data")]
public sealed partial class Site
{
    public Guid Id { get; set; }

    [StringLength(100)]
    public string Name { get; set; } = "";

    [Reference<Country>]
    public Guid? CountryId { get; set; }

    [Reference<City>(DataSourceCriteria = """{"field":"CountryId","op":"eq","var":"this.CountryId"}""")]
    public Guid? CityId { get; set; }
}
