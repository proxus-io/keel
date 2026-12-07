using Microsoft.CodeAnalysis;

namespace Keel.Generators.Tests;

/// <summary>[Reference(DataSourceCriteria)]: the emitted descriptor metadata and the rules of KEEL043.</summary>
public sealed class DataSourceGeneratorTests
{
    private const string Module = """[assembly: Keel.KeelModule("Test")]""";

    private const string Targets = """
        [Entity] public partial class Country { public Guid Id { get; set; } public string Name { get; set; } = ""; }
        [Entity] public partial class City
        {
            public Guid Id { get; set; }
            public string Name { get; set; } = "";
            [Reference<Country>] public Guid CountryId { get; set; }
            public bool Active { get; set; }
        }
        """;

    private static string Holder(string criteria, string extra = "") => Targets + $$"""
        [Entity] public partial class Site
        {
            public Guid Id { get; set; }
            [Reference<Country>] public Guid? CountryId { get; set; }
            public System.Text.Json.JsonElement? Data { get; set; }
            [Reference<City>(DataSourceCriteria = {{criteria}})] public Guid? CityId { get; set; }
            {{extra}}
        }
        """;

    private static string Q(string json) => "\"\"\"" + json + "\"\"\"";

    public static TheoryData<string> Cases => new()
    {
        Holder(Q("""{"field":"CountryId","op":"eq""")), // malformed JSON
        Holder(Q("""{"field":"Nope","op":"eq","value":1}""")), // unknown target field
        Holder(Q("""{"field":"CountryId","op":"eq","var":"this.Nope"}""")), // unknown parameter
        Holder(Q("""{"field":"CountryId","op":"eq","var":"this.CityId"}""")), // the reference itself
        Holder(Q("""{"field":"Name","op":"eq","var":"this.Data"}""")), // JSON members are not parameters
        Holder(Q("""{"field":"CountryId","op":"eq","var":"self.CountryId"}""")), // unknown variable
        Holder(Q("""{"field":"CountryId","op":"eq","var":"this.Country.Name"}""")), // no paths in parameters
        Holder(Q("""{"field":"CountryId","op":"like","var":"this.CountryId"}""")), // unknown operator
        Holder(Q("""{"collection":"Lines","op":"any"}""")), // collection criteria
        // Parameters objects cannot declare data sources.
        Targets + "[ParametersObject] public partial class P { [Reference<City>(DataSourceCriteria = \"{\\\"const\\\":true}\")] public Guid? CityId { get; set; } }",
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Reports_KEEL043(string source)
    {
        var run = GeneratorHarness.Run(GeneratorHarness.Compile(Module, "using Keel;\n" + source));
        Assert.Contains("KEEL043", run.GeneratorDiagnostics.Select(d => d.Id));
        Assert.All(run.GeneratorDiagnostics.Where(d => d.Id == "KEEL043"), d =>
        {
            Assert.Equal(DiagnosticSeverity.Error, d.Severity);
            Assert.NotEqual(Location.None, d.Location);
        });
    }

    [Fact]
    public void ValidDataSource_IsEmitted_WithItsParameters()
    {
        var criteria = Q("""{"and":[{"field":"CountryId","op":"eq","var":"this.CountryId"},{"field":"Country.Name","op":"ne","var":"this.CountryId"},{"field":"Active","op":"eq","value":true},{"field":"Name","op":"in","values":[{"var":"this.Label"},"x"]}]}""");
        var run = GeneratorHarness.Run(GeneratorHarness.Compile(Module, "using Keel;\n" + Holder(criteria, "public string? Label { get; set; }")));
        run.AssertNoErrors();
        Assert.Empty(run.GeneratorDiagnostics);
        var site = run.Driver.GetRunResult().GeneratedTrees.Single(t => Path.GetFileName(t.FilePath) == "Site.g.cs").ToString();
        Assert.Contains("DataSourceCriteria = ", site);
        Assert.Contains("DataSourceParameters = [\"CountryId\", \"Label\"],", site);
        Assert.Equal(1, site.Split("DataSourceCriteria = ").Length - 1);
    }
}
