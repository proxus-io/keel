using Microsoft.CodeAnalysis;

namespace Keel.Generators.Tests;

/// <summary>[Currency] (row currency) and [Member(ConvertUnits)]: emitted metadata and KEEL078–KEEL080.</summary>
public sealed class MemberCurrencyGeneratorTests
{
    private const string Module = """[assembly: Keel.KeelModule("Test")]""";

    private static string Entity(string member) => "[Entity] public partial class E { public Guid Id { get; set; } " + member + " }";

    public static TheoryData<string, string> Cases => new()
    {
        { "KEEL078", Entity("[Currency(\"Missing\")] public decimal Amount { get; set; }") },
        { "KEEL078", Entity("public int Code { get; set; } [Currency(nameof(Code))] public decimal Amount { get; set; }") },
        { "KEEL079", Entity("public string? Code { get; set; } [Currency(nameof(Code))] public bool Amount { get; set; }") },
        { "KEEL079", Entity("public string? Code { get; set; } [Currency(nameof(Code)), Member(Unit = \"kg\")] public decimal Amount { get; set; }") },
        { "KEEL079", Entity("public string? Code { get; set; } [Currency(nameof(Code)), Member(Format = \"currency:EUR\")] public decimal Amount { get; set; }") },
        { "KEEL079", Entity("public string? Code { get; set; } [Currency(nameof(Code)), Member(Format = \"percent\")] public decimal Amount { get; set; }") },
        { "KEEL080", Entity("[Member(ConvertUnits = true)] public double T { get; set; }") },
        { "KEEL080", Entity("[Member(Ucum = \"Hz\", ConvertUnits = true)] public double F { get; set; }") },
        { "KEEL080", Entity("[Member(Ucum = \"Cel\", Format = \"percent\", ConvertUnits = true)] public double T { get; set; }") },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Reports(string id, string source)
    {
        var run = GeneratorHarness.Run(GeneratorHarness.Compile(Module, "using Keel;\n" + source));
        var d = Assert.Single(run.GeneratorDiagnostics, d => d.Id == id);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
    }

    [Fact]
    public void RowCurrency_AndConversion_AreEmitted()
    {
        var source = "using Keel;\n" + Entity("""
            [Member(Hidden = true)] public string? Code { get; set; }
            [Currency(nameof(Code))] public decimal Amount { get; set; }
            [Currency(nameof(Code)), Member(Format = "currency")] public double? Net { get; set; }
            [Member(Format = "currency")] public decimal Fee { get; set; }
            [Member(Unit = "°C", Ucum = "Cel", ConvertUnits = true)] public double Temp { get; set; }
            """);
        var run = GeneratorHarness.Run(GeneratorHarness.Compile(Module, source));
        run.AssertNoErrors();
        Assert.Empty(run.GeneratorDiagnostics);
        var e = run.Driver.GetRunResult().GeneratedTrees.Single(t => Path.GetFileName(t.FilePath) == "E.g.cs").ToString();
        Assert.Equal(2, e.Split("CurrencyMember = \"Code\",").Length - 1);
        Assert.Equal(3, e.Split("Format = \"currency\",").Length - 1);
        Assert.Contains("ConvertUnits = true,", e);
    }
}
