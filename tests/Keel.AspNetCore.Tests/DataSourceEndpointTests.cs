namespace Keel.AspNetCore.Tests;

/// <summary>
/// Dependent lookups on the sample host (<see cref="Site.CityId"/>: cities of the site's country): the candidates endpoint binds the data
/// source criteria server-side and never crosses tenants; create, patch, bulk edit and import reject a city outside the data source.
/// </summary>
public sealed class DataSourceEndpointTests(ApiFixture api)
{
    private static readonly string S = Site.EntityId;
    private static readonly string Candidates = $"/api/data/{S}/candidates/CityId";

    private sealed record World(Guid Turkey, Guid Germany, Guid Istanbul, Guid Ankara, Guid Berlin);

    private static async Task<Guid> CreateAsync(Tenant t, string entity, string body) =>
        (await (await t.Manager.PostJson($"/api/data/{entity}", body)).Json(HttpStatusCode.Created)).GetProperty("Id").GetGuid();

    private static async Task<World> SeedAsync(Tenant t)
    {
        var tr = await CreateAsync(t, Country.EntityId, """{"name":"Turkey","code":"TR"}""");
        var de = await CreateAsync(t, Country.EntityId, """{"name":"Germany","code":"DE"}""");
        Task<Guid> NewCity(Guid country, string name) => CreateAsync(t, Sample.Inventory.City.EntityId, $$"""{"name":"{{name}}","countryId":"{{country}}"}""");
        return new World(tr, de, await NewCity(tr, "Istanbul"), await NewCity(tr, "Ankara"), await NewCity(de, "Berlin"));
    }

    private static async Task<List<string>> NamesAsync(HttpClient client, string body)
    {
        var page = await (await client.PostJson(Candidates, body)).Json();
        return [.. page.GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("Name").GetString()!)];
    }

    [Fact]
    public async Task Candidates_AreTheCitiesOfTheGivenCountry_AndANullCountryHasNone()
    {
        var t = new Tenant(api);
        var w = await SeedAsync(t);
        var sort = """ "query":{"sort":[{"field":"Name"}],"select":["Id","Name","Country.Name"]} """;
        Assert.Equal(["Ankara", "Istanbul"], await NamesAsync(t.Manager, $$"""{"this":{"CountryId":"{{w.Turkey}}"},{{sort}}}"""));
        Assert.Equal(["Berlin"], await NamesAsync(t.Manager, $$"""{"this":{"CountryId":"{{w.Germany}}"},{{sort}}}"""));
        Assert.Empty(await NamesAsync(t.Manager, $$"""{"this":{"CountryId":null},{{sort}}}"""));
        Assert.Empty(await NamesAsync(t.Manager, $$"""{{{sort}}}"""));
        // The client's filter (search) is ANDed with the data source, never replaces it.
        Assert.Equal(["Ankara"], await NamesAsync(t.Manager,
            $$$"""{"this":{"CountryId":"{{{w.Turkey}}}"},"query":{"filter":{"or":[{"field":"Name","op":"contains","value":"kar"},{"field":"Name","op":"eq","value":"Berlin"}]},"sort":[{"field":"Name"}]}}"""));
        // A reference without a data source lists every readable target.
        var countries = await (await t.Manager.PostJson($"/api/data/{S}/candidates/CountryId", """{"query":{"sort":[{"field":"Name"}]}}""")).Json();
        Assert.Equal(2, countries.GetProperty("rows").GetArrayLength());
    }

    [Theory]
    [InlineData("Name", """{}""")] // not a reference
    [InlineData("Nope", """{}""")] // unknown member
    [InlineData("CityId", """{"this":{"Name":"x"}}""")] // not a parameter
    [InlineData("CityId", """{"this":{"CountryId":{"var":"now"}}}""")] // values are scalars
    [InlineData("CityId", """{"query":{"groupBy":"Name"}}""")] // rows only
    [InlineData("CityId", """{"extra":1}""")]
    public async Task MalformedRequests_Are400(string member, string body) =>
        await (await new Tenant(api).Manager.PostJson($"/api/data/{S}/candidates/{member}", body)).Problem(HttpStatusCode.BadRequest);

    [Fact]
    public async Task Candidates_NeverCrossTenants()
    {
        var mine = new Tenant(api);
        var other = new Tenant(api);
        var w = await SeedAsync(mine);
        var foreign = await SeedAsync(other);
        // The other tenant's country id finds nothing here, and our own query never shows their cities.
        Assert.Empty(await NamesAsync(mine.Manager, $$$"""{"this":{"CountryId":"{{{foreign.Turkey}}}"}}"""));
        Assert.Empty(await NamesAsync(other.Manager, $$$"""{"this":{"CountryId":"{{{w.Turkey}}}"}}"""));
        var all = await NamesAsync(mine.Manager, $$$$"""{"this":{"CountryId":"{{{{w.Turkey}}}}"},"query":{"filter":{"field":"CountryId","op":"isNotNull"}}}""");
        Assert.Equal(2, all.Count);
    }

    [Fact]
    public async Task CallerWithoutAccess_GetsTheSameAnswerForEveryMember()
    {
        var t = new Tenant(api);
        await SeedAsync(t);
        var sales = t.As(Guid.CreateVersion7(), SampleRoles.Sales); // no grant on Site at all
        var unknown = await (await sales.PostJson($"/api/data/{S}/candidates/Nope", "{}")).Problem(HttpStatusCode.BadRequest);
        var hidden = await (await sales.PostJson(Candidates, "{}")).Problem(HttpStatusCode.BadRequest);
        Assert.Equal(unknown, hidden);
    }

    [Fact]
    public async Task CreatePatchAndBulk_RejectACityOfAnotherCountry()
    {
        var t = new Tenant(api);
        var w = await SeedAsync(t);
        var bad = await t.Manager.PostJson($"/api/data/{S}", $$"""{"name":"Plant","countryId":"{{w.Turkey}}","cityId":"{{w.Berlin}}"}""");
        var problem = await bad.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Contains("keel.validation.dataSource", problem);
        Assert.DoesNotContain("Berlin", problem);

        var site = await CreateAsync(t, S, $$"""{"name":"Plant","countryId":"{{w.Turkey}}","cityId":"{{w.Istanbul}}"}""");
        // Changing the country alone invalidates the city.
        await (await t.Manager.PatchJson($"/api/data/{S}/{site}", $$"""{"countryId":"{{w.Germany}}"}""")).Problem(HttpStatusCode.BadRequest);
        await (await t.Manager.PatchJson($"/api/data/{S}/{site}", $$"""{"countryId":"{{w.Germany}}","cityId":"{{w.Berlin}}"}""")).Json();

        var bulk = await (await t.Manager.PostJson($"/api/data/{S}/bulk", $$$"""{"ids":["{{{site}}}"],"set":{"cityId":"{{{w.Ankara}}}"}}""")).Json();
        Assert.NotEqual("committed", bulk.GetProperty("status").GetString());
        var stored = await (await t.Manager.GetAsync($"/api/data/{S}/{site}")).Json();
        Assert.Equal(w.Berlin, stored.GetProperty("CityId").GetGuid());
    }

    [Fact]
    public async Task Import_RejectsRowsOutsideTheDataSource()
    {
        var t = new Tenant(api);
        await SeedAsync(t);
        var upload = await (await ImportEndpointTests.Upload(t.Manager, S,
            ImportEndpointTests.Csv("Name,Country,City\nGood,Turkey,Ankara\nBad,Turkey,Berlin\n"), "sites.csv")).Json(HttpStatusCode.Created);
        var id = upload.GetProperty("importId").GetGuid();
        var mapping = ImportEndpointTests.Mapping((0, "Name", null), (1, "CountryId", "display"), (2, "CityId", "display"));
        var preview = await ImportEndpointTests.Stream(t.Manager, $"/api/imports/{id}/preview", mapping);
        var summary = preview[^1].Data.GetProperty("summary");
        Assert.Equal(1, summary.GetProperty("new").GetInt32());
        Assert.Equal(1, summary.GetProperty("error").GetInt32());
    }
}
