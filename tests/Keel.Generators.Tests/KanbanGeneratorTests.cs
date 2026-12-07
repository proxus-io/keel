using Microsoft.CodeAnalysis;

namespace Keel.Generators.Tests;

/// <summary>[Kanban]: the emitted board descriptors and the rules of KEEL042.</summary>
public sealed class KanbanGeneratorTests
{
    private const string Module = """[assembly: Keel.KeelModule("Test")]""";
    private const string Enums = "public enum S { Open, Doing, Done } public enum P { Low, High } ";
    private const string Members = "public Guid Id { get; set; } public string Title { get; set; } = \"\"; public S Status { get; set; } " +
        "public P Priority { get; set; } public S? Maybe { get; set; } [Member(Filterable = false)] public S Hidden { get; set; } " +
        "public int Points { get; set; } public System.Text.Json.JsonElement? Data { get; set; } [File] public Guid? Doc { get; set; } ";

    private static string Entity(string boards) => Enums + "[Entity(DisplayMember = nameof(T.Title)), " + boards + "] public partial class T { " + Members + "}";

    public static TheoryData<string> Cases => new()
    {
        // Not an entity.
        Enums + "[Telemetry(\"At\"), Kanban(\"Status\")] public partial class R { public S Status { get; set; } public DateTimeOffset At { get; set; } }",
        // Names.
        Entity("Kanban(nameof(T.Status), Name = \"not valid\")"),
        Entity("Kanban(nameof(T.Status)), Kanban(nameof(T.Priority), Name = \"Status\")"),
        // Grouping member.
        Entity("Kanban(\"Nope\")"),
        Entity("Kanban(nameof(T.Points))"),
        Entity("Kanban(nameof(T.Maybe))"),
        Entity("Kanban(nameof(T.Hidden))"),
        // Card members.
        Entity("Kanban(nameof(T.Status), CardMembers = [\"Nope\"])"),
        Entity("Kanban(nameof(T.Status), CardMembers = [nameof(T.Status)])"),
        Entity("Kanban(nameof(T.Status), CardMembers = [nameof(T.Points), nameof(T.Points)])"),
        Entity("Kanban(nameof(T.Status), CardMembers = [nameof(T.Data)])"),
        Entity("Kanban(nameof(T.Status), CardMembers = [nameof(T.Doc)])"),
        Entity("Kanban(nameof(T.Status), CardMembers = [nameof(T.Title), nameof(T.Points), nameof(T.Priority), nameof(T.Maybe), nameof(T.Id)])"),
        // WIP limits.
        Entity("Kanban(nameof(T.Status), WipLimits = [\"Doing\"])"),
        Entity("Kanban(nameof(T.Status), WipLimits = [\"Doing:x\"])"),
        Entity("Kanban(nameof(T.Status), WipLimits = [\"Nope:3\"])"),
        Entity("Kanban(nameof(T.Status), WipLimits = [\"Doing:3\", \"Doing:4\"])"),
        Entity("Kanban(nameof(T.Status), WipLimits = [\"Doing:0\"])"),
        Entity("Kanban(nameof(T.Status), WipLimits = [\"Doing:10001\"])"),
        // Defaults.
        Entity("Kanban(nameof(T.Status), Default = true), Kanban(nameof(T.Priority), Default = true)"),
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Reports_KEEL042(string source)
    {
        var run = GeneratorHarness.Run(GeneratorHarness.Compile(Module, "using Keel;\n" + source));
        Assert.Contains("KEEL042", run.GeneratorDiagnostics.Select(d => d.Id));
        Assert.All(run.GeneratorDiagnostics.Where(d => d.Id == "KEEL042"), d =>
        {
            Assert.Equal(DiagnosticSeverity.Error, d.Severity);
            Assert.NotEqual(Location.None, d.Location);
        });
    }

    [Fact]
    public void ParametersObject_CannotDeclareABoard()
    {
        var run = GeneratorHarness.Run(GeneratorHarness.Compile(Module,
            "using Keel;\n" + Enums + "[ParametersObject, Kanban(\"Status\")] public partial class Q { public S Status { get; set; } }"));
        Assert.Contains("KEEL042", run.GeneratorDiagnostics.Select(d => d.Id));
    }

    [Fact]
    public void ValidBoards_EmitTheDescriptors()
    {
        var source = "using Keel;\n" + Entity(
            "Kanban(nameof(T.Status), CardMembers = [nameof(T.Priority), nameof(T.Points)], WipLimits = [\"Doing:3\", \" Done : 10 \"], Default = true), " +
            "Kanban(nameof(T.Priority), Name = \"ByPriority\", Caption = \"Priority lanes\")");
        var run = GeneratorHarness.Run(GeneratorHarness.Compile(Module, source));
        run.AssertNoErrors();
        Assert.Empty(run.GeneratorDiagnostics);
        var t = run.Driver.GetRunResult().GeneratedTrees.Single(x => Path.GetFileName(x.FilePath) == "T.g.cs").ToString();
        Assert.Contains("""new global::Keel.Metadata.KanbanDescriptor { Name = "Status", Caption = null, Member = 2, CardMembers = [3, 6], WipLimits = [new global::Keel.Metadata.KanbanWipLimit(1L, 3), new global::Keel.Metadata.KanbanWipLimit(2L, 10)], Default = true },""", t);
        Assert.Contains("""new global::Keel.Metadata.KanbanDescriptor { Name = "ByPriority", Caption = "Priority lanes", Member = 3, CardMembers = [], WipLimits = [], Default = false },""", t);
    }
}
