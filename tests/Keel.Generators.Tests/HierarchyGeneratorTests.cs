using Microsoft.CodeAnalysis;

namespace Keel.Generators.Tests;

/// <summary>[Hierarchy]: the emitted descriptor metadata and the rules of KEEL035.</summary>
public sealed class HierarchyGeneratorTests
{
    private const string Module = """[assembly: Keel.KeelModule("Test")]""";
    private const string Id = "public Guid Id { get; set; } ";
    private const string Parent = "[Reference<A>] public Guid? ParentId { get; set; } ";

    public const string Assets = """
        using Keel;

        namespace Demo.Inventory;

        public enum AssetKind { Site, Area, Line }

        [Entity, Hierarchy(nameof(ParentId), MaxDepth = 5)]
        public partial class Asset
        {
            public Guid Id { get; set; }
            public string Name { get; set; } = "";
            public AssetKind Kind { get; set; }
            [Reference<Asset>] public Guid? ParentId { get; set; }
        }
        """;

    public static TheoryData<string> Cases => new()
    {
        // Not a stored entity.
        "[Telemetry(\"At\"), Hierarchy(\"ParentId\")] public partial class T { public DateTimeOffset At { get; set; } public Guid? ParentId { get; set; } }",
        "[ParametersObject, Hierarchy(\"ParentId\")] public partial class P { public Guid? ParentId { get; set; } }",
        // The parent member.
        "[Entity, Hierarchy(\"Nope\")] public partial class A { " + Id + Parent + "}",
        "[Entity, Hierarchy(nameof(ParentId))] public partial class A { " + Id + "public Guid? ParentId { get; set; } }",
        "[Entity, Hierarchy(nameof(ParentId))] public partial class A { " + Id + "[Reference<A>] public Guid ParentId { get; set; } }",
        "[Entity] public partial class B { " + Id + "} [Entity, Hierarchy(nameof(ParentId))] public partial class A { " + Id + "[Reference<B>] public Guid? ParentId { get; set; } }",
        "[Entity, Hierarchy(nameof(Id))] public partial class A { " + Id + Parent + "}",
        // Depth limit and the reserved path column.
        "[Entity, Hierarchy(nameof(ParentId), MaxDepth = 0)] public partial class A { " + Id + Parent + "}",
        "[Entity, Hierarchy(nameof(ParentId), MaxDepth = 65)] public partial class A { " + Id + Parent + "}",
        "[Entity, Hierarchy(nameof(ParentId))] public partial class A { " + Id + Parent + "public string TreePath { get; set; } = \"\"; }",
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Reports_KEEL035(string source)
    {
        var run = GeneratorHarness.Run(GeneratorHarness.Compile(Module, "using Keel;\n" + source));
        Assert.Contains("KEEL035", run.GeneratorDiagnostics.Select(d => d.Id));
        Assert.All(run.GeneratorDiagnostics.Where(d => d.Id == "KEEL035"), d =>
        {
            Assert.Equal(DiagnosticSeverity.Error, d.Severity);
            Assert.NotEqual(Location.None, d.Location);
            Assert.Contains("[Hierarchy]", d.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
        });
    }

    [Fact]
    public void ValidTree_EmitsTheHierarchyDescriptor()
    {
        var run = GeneratorHarness.Run(GeneratorHarness.Compile(TestSources.InventoryModule, Assets));
        run.AssertNoErrors();
        Assert.Empty(run.GeneratorDiagnostics);
        var asset = run.Driver.GetRunResult().GeneratedTrees.Single(t => t.FilePath.EndsWith("Demo.Inventory.Asset.g.cs", StringComparison.Ordinal)).ToString();
        Assert.Contains("Hierarchy = new global::Keel.Metadata.HierarchyDescriptor { ParentIndex = 3, MaxDepth = 5 },", asset);
    }

    [Fact]
    public void DefaultDepth_Is16()
    {
        var run = GeneratorHarness.Run(GeneratorHarness.Compile(TestSources.InventoryModule, Assets.Replace(", MaxDepth = 5", "", StringComparison.Ordinal)));
        run.AssertNoErrors();
        var asset = run.Driver.GetRunResult().GeneratedTrees.Single(t => t.FilePath.EndsWith("Demo.Inventory.Asset.g.cs", StringComparison.Ordinal)).ToString();
        Assert.Contains("ParentIndex = 3, MaxDepth = 16 }", asset);
    }

    [Fact]
    public void SampleLocation_IsATree()
    {
        var d = Sample.Inventory.Location.Descriptor;
        Assert.NotNull(d.Hierarchy);
        Assert.Equal("ParentId", d.HierarchyParent!.Name);
        Assert.Equal(6, d.Hierarchy!.MaxDepth);
        Assert.Null(Sample.Inventory.Product.Descriptor.Hierarchy);
    }
}
