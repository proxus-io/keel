using Microsoft.CodeAnalysis;

namespace Keel.Generators.Tests;

/// <summary>[Semantic], unit semantics of [Member] and [assembly: KeelVocabulary]: emitted metadata and KEEL050–KEEL053.</summary>
public sealed class SemanticGeneratorTests
{
    private const string Module = """[assembly: Keel.KeelModule("Test")]""";

    private static string Entity(string members, string classAttributes = "") =>
        "using Keel;\n" + classAttributes + "[Entity] public partial class E { public Guid Id { get; set; } " + members + " }";

    private static (string Entity, string? Vocabulary) RunValid(params string[] sources)
    {
        var run = GeneratorHarness.Run(GeneratorHarness.Compile([Module, .. sources]));
        run.AssertNoErrors();
        Assert.Empty(run.GeneratorDiagnostics);
        var trees = run.Driver.GetRunResult().GeneratedTrees;
        return (trees.Single(t => Path.GetFileName(t.FilePath) == "E.g.cs").ToString(),
            trees.SingleOrDefault(t => Path.GetFileName(t.FilePath).EndsWith(".Vocabulary.g.cs", StringComparison.Ordinal))?.ToString());
    }

    [Fact]
    public void Ids_AreClassifiedExpandedAndEmitted()
    {
        var (e, vocabulary) = RunValid(
            """[assembly: Keel.KeelVocabulary("eclass", "https://api.eclass-cdp.com/")]""",
            "public enum Kind { [Keel.Semantic(\"quantitykind:Pressure\")] Pressure, Flow }",
            Entity("""
                [Semantic("schema:name", Also = ["0173-1#02-AAO677#002", "eclass:0173-1-02-AAO677"])] public string Name { get; set; } = "";
                [Semantic("nsu=http://opcfoundation.org/UA/;i=2253")] public string? Node { get; set; }
                [Semantic("https://example.com/vocab#code")] public string? Code { get; set; }
                [Member(Unit = "°C", QuantityKind = "quantitykind:Temperature", UnitIri = "unit:DEG_C", Ucum = "Cel")] public double T { get; set; }
                public Kind Kind { get; set; }
                """, "[Semantic(\"schema:Product\")]\n"));
        Assert.Contains("""Semantic = new global::Keel.Metadata.SemanticDescriptor { Primary = new global::Keel.Metadata.SemanticIdDescriptor("https://schema.org/Product", global::Keel.Metadata.SemanticScheme.Iri) },""", e);
        Assert.Contains("""new global::Keel.Metadata.SemanticIdDescriptor("https://schema.org/name", global::Keel.Metadata.SemanticScheme.Iri), Also = [new global::Keel.Metadata.SemanticIdDescriptor("0173-1#02-AAO677#002", global::Keel.Metadata.SemanticScheme.Irdi), new global::Keel.Metadata.SemanticIdDescriptor("https://api.eclass-cdp.com/0173-1-02-AAO677", global::Keel.Metadata.SemanticScheme.Iri)]""", e);
        Assert.Contains("""SemanticIdDescriptor("nsu=http://opcfoundation.org/UA/;i=2253", global::Keel.Metadata.SemanticScheme.OpcUaNodeId)""", e);
        Assert.Contains("""SemanticIdDescriptor("https://example.com/vocab#code", global::Keel.Metadata.SemanticScheme.Iri)""", e);
        Assert.Contains("""Quantity = new global::Keel.Metadata.QuantityDescriptor { QuantityKind = "http://qudt.org/vocab/quantitykind/Temperature", UnitIri = "http://qudt.org/vocab/unit/DEG_C", Ucum = "Cel" },""", e);
        Assert.Contains("""new global::Keel.Metadata.EnumValue("Pressure", 0L, "Pressure") { Semantic = new global::Keel.Metadata.SemanticDescriptor { Primary = new global::Keel.Metadata.SemanticIdDescriptor("http://qudt.org/vocab/quantitykind/Pressure", global::Keel.Metadata.SemanticScheme.Qudt) } },""", e);
        Assert.Contains("""new global::Keel.Metadata.EnumValue("Flow", 1L, "Flow"),""", e);
        Assert.NotNull(vocabulary);
        Assert.Contains("partial class TestModuleManifest", vocabulary);
        Assert.Contains("""new("eclass", "https://api.eclass-cdp.com/"),""", vocabulary);
    }

    [Fact]
    public void WithoutDeclarations_NothingIsEmitted()
    {
        var (e, vocabulary) = RunValid(Entity("[Member(Unit = \"bar\")] public double P { get; set; }"));
        Assert.DoesNotContain("Semantic =", e);
        Assert.DoesNotContain("Quantity =", e);
        Assert.Null(vocabulary);
    }

    public static TheoryData<string, string> Cases => new()
    {
        // KEEL050: not an id / malformed IRI.
        { "KEEL050", Entity("[Semantic(\"just words\")] public string? A { get; set; }") },
        { "KEEL050", Entity("[Semantic(\"\")] public string? A { get; set; }") },
        { "KEEL050", Entity("[Semantic(\"Product\")] public string? A { get; set; }") },
        { "KEEL050", Entity("[Semantic(\"https://\")] public string? A { get; set; }") },
        { "KEEL050", Entity("[Semantic(\"https://example.com/a<b>\")] public string? A { get; set; }") },
        { "KEEL050", Entity("[Semantic(\"https://example.com/%zz\")] public string? A { get; set; }") },
        { "KEEL050", Entity("[Semantic(\"urn:x\")] public string? A { get; set; }") },
        { "KEEL050", Entity("[Semantic(\"schema:\")] public string? A { get; set; }") },
        { "KEEL050", Entity("[Member(UnitIri = \"0173-1#02-AAO677#002\")] public double A { get; set; }") },
        // KEEL051: undeclared prefix.
        { "KEEL051", Entity("[Semantic(\"eclass:AAO677\")] public string? A { get; set; }") },
        { "KEEL051", Entity("public string? A { get; set; }", "[Semantic(\"foaf:Person\")]\n") },
        { "KEEL051", Entity("[Member(QuantityKind = \"qk:Temperature\")] public double A { get; set; }") },
        // KEEL052: duplicates.
        { "KEEL052", Entity("[Semantic(\"schema:name\")] public string? A { get; set; } [Semantic(\"https://schema.org/name\")] public string? B { get; set; }") },
        { "KEEL052", Entity("[Semantic(\"schema:name\", Also = [\"schema:name\"])] public string? A { get; set; }") },
        { "KEEL052", Entity("public K V { get; set; }") + "\npublic enum K { [Semantic(\"schema:A\")] X, [Semantic(\"schema:A\")] Y }" },
        // KEEL053: misplaced declarations, bad units, bad vocabularies.
        { "KEEL053", Entity("[Member(Ucum = \"Cel\")] public string? A { get; set; }") },
        { "KEEL053", Entity("[Member(Ucum = \"deg C\")] public double A { get; set; }") },
        { "KEEL053", Entity("[Semantic(\"schema:name\")] public string Computed => \"\";") },
        { "KEEL053", "using Keel;\n[ParametersObject] public partial class P { [Semantic(\"schema:name\")] public string? A { get; set; } }" },
        { "KEEL053", "[assembly: Keel.KeelVocabulary(\"schema\", \"https://example.com/\")]" },
        { "KEEL053", "[assembly: Keel.KeelVocabulary(\"http\", \"https://example.com/\")]" },
        { "KEEL053", "[assembly: Keel.KeelVocabulary(\"1x\", \"https://example.com/\")]" },
        { "KEEL053", "[assembly: Keel.KeelVocabulary(\"ex\", \"https://example.com/x\")]" },
        { "KEEL053", "[assembly: Keel.KeelVocabulary(\"ex\", \"not an iri/\")]" },
        { "KEEL053", "[assembly: Keel.KeelVocabulary(\"ex\", \"https://a.example/\")]\n[assembly: Keel.KeelVocabulary(\"ex\", \"https://b.example/\")]" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Reports(string id, string source)
    {
        var run = GeneratorHarness.Run(GeneratorHarness.Compile(Module, source));
        Assert.Contains(id, run.GeneratorDiagnostics.Select(d => d.Id));
        Assert.All(run.GeneratorDiagnostics.Where(d => d.Id == id), d =>
        {
            Assert.Equal(DiagnosticSeverity.Error, d.Severity);
            Assert.NotEqual(Location.None, d.Location);
        });
    }

    [Theory]
    [InlineData("i=85")]
    [InlineData("ns=2;s=Pump 01")]
    [InlineData("ns=2;g=09087e75-8e5e-499b-954f-f2a9603db28a")]
    [InlineData("0112/2///61360_4#AAA001#001")]
    [InlineData("urn:isbn:0451450523")]
    [InlineData("http://qudt.org/vocab/unit/BAR")]
    public void Accepts(string id)
    {
        var run = GeneratorHarness.Run(GeneratorHarness.Compile(Module, Entity($"[Semantic(\"{id}\")] public string? A {{ get; set; }}")));
        Assert.DoesNotContain(run.GeneratorDiagnostics, d => d.Id.StartsWith("KEEL05", StringComparison.Ordinal));
    }
}
