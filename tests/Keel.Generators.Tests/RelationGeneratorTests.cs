using Microsoft.CodeAnalysis;

namespace Keel.Generators.Tests;

/// <summary>Relation declarations on [Reference] / [ManyToMany]: the emitted <c>RelationDeclaration</c> and KEEL046–KEEL049.</summary>
public sealed class RelationGeneratorTests
{
    private const string Module = """[assembly: Keel.KeelModule("Test")]""";
    private const string Line = "[Entity] public partial class Line { public Guid Id { get; set; } public string Name { get; set; } = \"\"; } ";
    private const string Doc = "[Entity] public partial class Doc { public Guid Id { get; set; } public string Name { get; set; } = \"\"; } ";

    private static string Machine(string members, string classAttributes = "") =>
        Line + Doc + "[Entity" + classAttributes + "] public partial class Machine { public Guid Id { get; set; } public string Name { get; set; } = \"\"; " + members + "}";

    private static RunOutput Run(string source) =>
        GeneratorHarness.Run(GeneratorHarness.Compile(Module, "using Keel;\n" + source));

    [Fact]
    public void Declarations_AreEmitted()
    {
        var run = Run(Machine(
            "[Reference<Line>(Relation = \"partOf\", Inverse = \"hasPart\", RelationCaption = \"Part of\", Containment = true)] public Guid LineId { get; set; } " +
            "[Reference<Machine>(Relation = \"feeds\", Inverse = \"fedBy\", Transitive = true)] public Guid? FeedsId { get; set; } " +
            "[Reference<Line>(Relation = \"\")] public Guid? AuditLineId { get; set; } " +
            "[Reference<Line>] public Guid? OtherLineId { get; set; } ",
            ", ManyToMany<Doc>(Relation = \"documentedBy\", Inverse = \"documents\")"));
        run.AssertNoErrors();
        Assert.Empty(run.GeneratorDiagnostics);
        var code = run.Driver.GetRunResult().GeneratedTrees.Single(t => Path.GetFileName(t.FilePath) == "Machine.g.cs").ToString();
        Assert.Contains("""Relation = new global::Keel.Metadata.RelationDeclaration { Name = "partOf", Inverse = "hasPart", Caption = "Part of", Containment = true },""", code);
        Assert.Contains("""Relation = new global::Keel.Metadata.RelationDeclaration { Name = "feeds", Inverse = "fedBy", Transitive = true },""", code);
        Assert.Contains("""Relation = new global::Keel.Metadata.RelationDeclaration { Name = "" },""", code);
        Assert.Contains("""Relation = new global::Keel.Metadata.RelationDeclaration { Name = "documentedBy", Inverse = "documents" },""", code);
        Assert.Equal(4, code.Split("RelationDeclaration").Length - 1); // OtherLineId: defaults, nothing emitted
    }

    [Fact]
    public void SemanticIds_AreExpandedAndEmitted()
    {
        var run = Run(Machine(
            "[Reference<Line>(Relation = \"partOf\", Inverse = \"hasPart\", RelationSemantic = \"schema:isPartOf\", InverseSemantic = \"https://schema.org/hasPart\")] public Guid LineId { get; set; } ",
            ", ManyToMany<Doc>(RelationSemantic = \"0173-1#02-AAO677#002\")"));
        run.AssertNoErrors();
        Assert.Empty(run.GeneratorDiagnostics);
        var code = run.Driver.GetRunResult().GeneratedTrees.Single(t => Path.GetFileName(t.FilePath) == "Machine.g.cs").ToString();
        Assert.Contains("""Semantic = new global::Keel.Metadata.SemanticDescriptor { Primary = new global::Keel.Metadata.SemanticIdDescriptor("https://schema.org/isPartOf", global::Keel.Metadata.SemanticScheme.Iri) }""", code);
        Assert.Contains("""InverseSemantic = new global::Keel.Metadata.SemanticDescriptor { Primary = new global::Keel.Metadata.SemanticIdDescriptor("https://schema.org/hasPart", global::Keel.Metadata.SemanticScheme.Iri) }""", code);
        Assert.Contains("SemanticScheme.Irdi", code);
    }

    public static TheoryData<string, string> Cases => new()
    {
        { "KEEL050", Machine("[Reference<Line>(RelationSemantic = \"not an id\")] public Guid LineId { get; set; } ") },
        { "KEEL051", Machine("[Reference<Line>(InverseSemantic = \"nope:hasPart\")] public Guid LineId { get; set; } ") },
        { "KEEL049", Machine("[Reference<Line>(Relation = \"\", RelationSemantic = \"schema:isPartOf\")] public Guid LineId { get; set; } ") },
        { "KEEL046", Machine("[Reference<Line>(Relation = \"part of\")] public Guid LineId { get; set; } ") },
        { "KEEL046", Machine("[Reference<Line>(Inverse = \"1parts\")] public Guid LineId { get; set; } ") },
        { "KEEL046", Machine("", ", ManyToMany<Doc>(Relation = \"docs-by\")") },
        { "KEEL047", Machine("[Reference<Line>(Relation = \"partOf\")] public Guid LineId { get; set; } [Reference<Line>(Relation = \"partOf\")] public Guid? L2Id { get; set; } ") },
        { "KEEL047", Machine("[Reference<Line>(Inverse = \"parts\")] public Guid LineId { get; set; } [Reference<Line>(Inverse = \"parts\")] public Guid? L2Id { get; set; } ") },
        { "KEEL047", Machine("[Reference<Machine>(Relation = \"feeds\", Inverse = \"fedBy\")] public Guid? AId { get; set; } [Reference<Machine>(Relation = \"fedBy\")] public Guid? BId { get; set; } ") },
        { "KEEL048", Machine("[Reference<Line>(Relation = \"partOf\", Transitive = true)] public Guid LineId { get; set; } ") },
        { "KEEL048", Machine("", ", ManyToMany<Doc>(Transitive = true)") },
        { "KEEL049", Machine("[Reference<Line>(Relation = \"\", Inverse = \"x\")] public Guid LineId { get; set; } ") },
        { "KEEL049", Machine("[Reference<Machine>(Relation = \"next\", Inverse = \"next\")] public Guid? NextId { get; set; } ") },
        { "KEEL049", "[Entity, Hierarchy(nameof(T.ParentId))] public partial class T { public Guid Id { get; set; } public string Name { get; set; } = \"\"; " +
            "[Reference<T>(Relation = \"\")] public Guid? ParentId { get; set; } }" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Reports(string id, string source)
    {
        var run = Run(source);
        Assert.True(run.GeneratorDiagnostics.Any(d => d.Id == id), string.Join("; ", run.GeneratorDiagnostics.Concat(run.Output.GetDiagnostics(TestContext.Current.CancellationToken)).Select(d => d.ToString())));
        Assert.All(run.GeneratorDiagnostics.Where(d => d.Id == id), d =>
        {
            Assert.Equal(DiagnosticSeverity.Error, d.Severity);
            Assert.NotEqual(Location.None, d.Location);
        });
    }
}
