using Microsoft.CodeAnalysis;

namespace Keel.Generators.Tests;

/// <summary>[Attachments] (descriptor and KEEL044) and dashboard discovery (manifest <c>Dashboards</c>, KEEL026).</summary>
public sealed class AttachmentsAndDashboardGeneratorTests
{
    private const string Module = """[assembly: Keel.KeelModule("Test")]""";
    private const string Members = "public Guid Id { get; set; } public string Title { get; set; } = \"\"; ";

    private static string Entity(string attachments) => "[Entity(DisplayMember = nameof(T.Title)), " + attachments + "] public partial class T { " + Members + "}";

    public static TheoryData<string> Cases => new()
    {
        "[Telemetry(\"At\"), Attachments] public partial class R { public DateTimeOffset At { get; set; } }",
        "[ParametersObject, Attachments] public partial class Q { public string Name { get; set; } = \"\"; }",
        Entity("Attachments(MaxCount = -1)"),
        Entity("Attachments(MaxCount = 1001)"),
        Entity("Attachments(MaxBytes = -5)"),
        Entity("Attachments(Accept = \"image/svg+xml\")"),
        Entity("Attachments(Accept = \"text/html;.txt\")"),
        Entity("Attachments(Accept = \".htm\")"),
        Entity("Attachments(Accept = \"not a type\")"),
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Reports_KEEL044(string source)
    {
        var run = GeneratorHarness.Run(GeneratorHarness.Compile(Module, "using Keel;\n" + source));
        Assert.Contains("KEEL044", run.GeneratorDiagnostics.Select(d => d.Id));
        Assert.All(run.GeneratorDiagnostics.Where(d => d.Id == "KEEL044"), d =>
        {
            Assert.Equal(DiagnosticSeverity.Error, d.Severity);
            Assert.NotEqual(Location.None, d.Location);
        });
    }

    [Fact]
    public void ValidAttachments_EmitTheDescriptor()
    {
        var run = GeneratorHarness.Run(GeneratorHarness.Compile(Module,
            "using Keel;\n" + Entity("Attachments(MaxCount = 5, MaxBytes = 1024, Accept = \" application/pdf ; .TXT \")")));
        run.AssertNoErrors();
        Assert.Empty(run.GeneratorDiagnostics);
        var t = run.Driver.GetRunResult().GeneratedTrees.Single(x => Path.GetFileName(x.FilePath) == "T.g.cs").ToString();
        Assert.Contains("Attachments = new global::Keel.Metadata.AttachmentsDescriptor { MaxCount = 5, MaxBytes = 1024L, Accept = [\"application/pdf\", \".txt\"] },", t);
    }

    [Fact]
    public void Dashboards_AreListedInTheManifest()
    {
        const string source = """
            using Keel;
            using Keel.Views;
            [Entity(DisplayMember = nameof(T.Title))] public partial class T { public Guid Id { get; set; } public string Title { get; set; } = ""; }
            public sealed class Ops : Dashboard
            {
                public override string Name => "Ops";
                public override void Configure(DashboardBuilder d) => d.Kpi("Count", T.EntityId);
            }
            """;
        var run = GeneratorHarness.Run(GeneratorHarness.Compile(Module, source));
        run.AssertNoErrors();
        var manifest = run.Driver.GetRunResult().GeneratedTrees.Select(x => x.ToString()).Single(x => x.Contains("KeelModuleManifest"));
        Assert.Contains("Dashboards { get; } =", manifest);
        Assert.Contains("new global::Ops(),", manifest);
    }

    [Theory]
    [InlineData("public abstract class Ops : Dashboard { }")]
    [InlineData("public sealed class Ops<X> : Dashboard { public override string Name => \"Ops\"; public override void Configure(DashboardBuilder d) { } }")]
    [InlineData("public sealed class Ops : Dashboard { private Ops() { } public override string Name => \"Ops\"; public override void Configure(DashboardBuilder d) { } }")]
    public void InvalidDashboardClasses_Report_KEEL026(string declaration)
    {
        var run = GeneratorHarness.Run(GeneratorHarness.Compile(Module, "using Keel;\nusing Keel.Views;\n" + declaration));
        Assert.Contains("KEEL026", run.GeneratorDiagnostics.Select(d => d.Id));
    }
}
