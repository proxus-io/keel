namespace DemoCenter.Module;

/// <summary>
/// Feature model.references in Acme: ten authors (v1, ids a0000000-…-000000000001 ..10) and, since v2, countries, cities and publishers for the
/// dependent lookup (ids c1000000 / c2000000 / c3000000-…). Re-runnable: each part is skipped when its first object exists.
/// </summary>
public sealed class AuthorSeed : IDemoSeed
{
    public string Feature => "model.references";
    public int Version => 2;

    private static readonly (string Name, string Country)[] Authors =
    [
        ("Eric Evans", "US"), ("Martin Fowler", "UK"), ("Robert C. Martin", "US"), ("David Thomas", "UK"), ("Martin Kleppmann", "DE"),
        ("Michael T. Nygard", "US"), ("Michael Feathers", "US"), ("Vaughn Vernon", "US"), ("Sam Newman", "UK"), ("Alex Petrov", "NL"),
    ];

    private static readonly (string Name, string Code, (string City, int Population)[] Cities)[] Countries =
    [
        ("Türkiye", "TR", [("Istanbul", 15_600_000), ("Ankara", 5_800_000), ("Izmir", 4_400_000), ("Bursa", 3_200_000)]),
        ("Germany", "DE", [("Berlin", 3_700_000), ("Munich", 1_500_000), ("Hamburg", 1_900_000)]),
        ("United States", "US", [("New York", 8_300_000), ("Chicago", 2_700_000), ("Seattle", 750_000)]),
    ];

    private static readonly (string Name, int Country, int City)[] Publishers =
        [("Kalkan Yayınları", 1, 1), ("Nordlicht Verlag", 2, 5), ("Harbor Press", 3, 9)];

    public static Guid AuthorId(int n) => DemoSeeds.Id("a0000000", n);
    public static Guid CountryId(int n) => DemoSeeds.Id("c1000000", n);
    public static Guid CityId(int n) => DemoSeeds.Id("c2000000", n);
    public static Guid PublisherId(int n) => DemoSeeds.Id("c3000000", n);

    public async ValueTask SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        await using var session = context.System(DemoTenants.Acme, "demo seed authors and geography");
        if (await session.GetAsync<Author>(AuthorId(1), cancellationToken: cancellationToken) is null)
        {
            for (var i = 0; i < Authors.Length; i++)
            {
                var author = context.Create<Author>(session, AuthorId(i + 1));
                author.Name = Authors[i].Name;
                author.Country = Authors[i].Country;
            }
        }
        if (await session.GetAsync<Country>(CountryId(1), cancellationToken: cancellationToken) is null)
        {
            var city = 0;
            for (var i = 0; i < Countries.Length; i++)
            {
                var c = context.Create<Country>(session, CountryId(i + 1));
                c.Name = Countries[i].Name;
                c.Code = Countries[i].Code;
                foreach (var (name, population) in Countries[i].Cities)
                {
                    var x = context.Create<City>(session, CityId(++city));
                    x.Name = name;
                    x.CountryId = c.Id;
                    x.Population = population;
                }
            }
            for (var i = 0; i < Publishers.Length; i++)
            {
                var p = context.Create<Publisher>(session, PublisherId(i + 1));
                p.Name = Publishers[i].Name;
                p.CountryId = CountryId(Publishers[i].Country);
                p.CityId = CityId(Publishers[i].City);
            }
        }
        await session.CommitAsync(cancellationToken);
    }
}
