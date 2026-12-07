using Microsoft.CodeAnalysis;

namespace Keel.Generators.Tests;

/// <summary>[Member(Format)]: the emitted descriptor metadata and the rules of KEEL040.</summary>
public sealed class MemberFormatGeneratorTests
{
    private const string Module = """[assembly: Keel.KeelModule("Test")]""";

    private static string Entity(string member) => "[Entity] public partial class E { public Guid Id { get; set; } " + member + " }";

    public static TheoryData<string> Cases => new()
    {
        Entity("[Member(Format = \"\")] public decimal V { get; set; }"),
        Entity("[Member(Format = \"money\")] public decimal V { get; set; }"),
        Entity("[Member(Format = \"currency:\")] public decimal V { get; set; }"),
        Entity("[Member(Format = \"currency:eur\")] public decimal V { get; set; }"),
        Entity("[Member(Format = \"currency:EURO\")] public decimal V { get; set; }"),
        Entity("[Member(Format = \"Percent\")] public double V { get; set; }"),
        // Not numeric.
        Entity("[Member(Format = \"percent\")] public string V { get; set; } = \"\";"),
        Entity("[Member(Format = \"currency:EUR\")] public bool V { get; set; }"),
        // With a unit.
        Entity("[Member(Format = \"percent\", Unit = \"%\")] public double V { get; set; }"),
        // Parameters objects follow the same rule.
        "[ParametersObject] public partial class P { [Member(Format = \"permille\")] public int V { get; set; } }",
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Reports_KEEL040(string source)
    {
        var run = GeneratorHarness.Run(GeneratorHarness.Compile(Module, "using Keel;\n" + source));
        Assert.Contains("KEEL040", run.GeneratorDiagnostics.Select(d => d.Id));
        Assert.All(run.GeneratorDiagnostics.Where(d => d.Id == "KEEL040"), d =>
        {
            Assert.Equal(DiagnosticSeverity.Error, d.Severity);
            Assert.NotEqual(Location.None, d.Location);
        });
    }

    [Fact]
    public void ValidFormats_AreEmitted()
    {
        var source = "using Keel;\n" + Entity("""
            [Member(Format = "percent")] public double Load { get; set; }
            [Member(Format = "currency:EUR")] public decimal Price { get; set; }
            [Member(Format = "currency:JPY")] public long? Yen { get; set; }
            public int Plain { get; set; }
            """);
        var run = GeneratorHarness.Run(GeneratorHarness.Compile(Module, source));
        run.AssertNoErrors();
        Assert.Empty(run.GeneratorDiagnostics);
        var e = run.Driver.GetRunResult().GeneratedTrees.Single(t => Path.GetFileName(t.FilePath) == "E.g.cs").ToString();
        Assert.Contains("Format = \"percent\",", e);
        Assert.Contains("Format = \"currency:EUR\",", e);
        Assert.Contains("Format = \"currency:JPY\",", e);
        Assert.Equal(3, e.Split("Format = ").Length - 1);
    }
}
