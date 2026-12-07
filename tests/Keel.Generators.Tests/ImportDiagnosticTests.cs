using Microsoft.CodeAnalysis;

namespace Keel.Generators.Tests;

/// <summary><c>[Importable]</c> / <c>[ImportKey]</c>: KEEL034 cases 1–6 and the emitted descriptor properties.</summary>
public sealed class ImportDiagnosticTests
{
    private const string Module = """[assembly: Keel.KeelModule("Test")]""";

    public static TheoryData<string> InvalidCases => new()
    {
        // 1: telemetry / parameters objects
        "[Telemetry(\"At\"), Importable(false)] public partial class T { public DateTimeOffset At { get; set; } }",
        "[ParametersObject, ImportKey(\"Code\")] public partial class P { public string Code { get; set; } = \"\"; }",
        // 2: not a stored member (missing, calculated)
        "[Entity, ImportKey(\"Nope\")] public partial class A { public Guid Id { get; set; } }",
        "[Entity, ImportKey(nameof(Twice))] public partial class A { public Guid Id { get; set; } public int Qty { get; set; } [Calculated(nameof(Qty))] public int Twice => Qty * 2; }",
        // 3: File, Sensitive, unsupported type
        "[Entity, ImportKey(nameof(Doc))] public partial class A { public Guid Id { get; set; } [File, Unique] public Guid? Doc { get; set; } }",
        "[Entity, ImportKey(nameof(Code))] public partial class A { public Guid Id { get; set; } [Sensitive, Unique] public string Code { get; set; } = \"\"; }",
        "[Entity, ImportKey(nameof(Amount))] public partial class A { public Guid Id { get; set; } [Unique] public decimal Amount { get; set; } }",
        // 4: not unique, or unique only in a group
        "[Entity, ImportKey(nameof(Code))] public partial class A { public Guid Id { get; set; } public string Code { get; set; } = \"\"; }",
        "[Entity, ImportKey(nameof(Code))] public partial class A { public Guid Id { get; set; } [Unique(Group = \"g\")] public string Code { get; set; } = \"\"; [Unique(Group = \"g\")] public int N { get; set; } }",
        // 5: not importable but keyed
        "[Entity, Importable(false), ImportKey(nameof(Code))] public partial class A { public Guid Id { get; set; } [Unique] public string Code { get; set; } = \"\"; }",
        // 6: the key member is not importable
        "[Entity, ImportKey(nameof(Code))] public partial class A { public Guid Id { get; set; } [Unique, Importable(false)] public string Code { get; set; } = \"\"; }",
    };

    [Theory]
    [MemberData(nameof(InvalidCases))]
    public void Reports_KEEL034(string source)
    {
        var run = GeneratorHarness.Run(GeneratorHarness.Compile(Module, "using Keel;\n" + source));
        var diagnostic = Assert.Single(run.GeneratorDiagnostics, d => d.Id == "KEEL034");
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.NotEqual(Location.None, diagnostic.Location);
    }

    [Fact]
    public void ValidDeclarations_EmitImportKeyAndFlags()
    {
        var run = GeneratorHarness.Run(GeneratorHarness.Compile(Module, """
            using Keel;
            [Entity, ImportKey(nameof(Code))] public partial class A { public Guid Id { get; set; } [Unique] public string Code { get; set; } = ""; [Importable(false)] public string Note { get; set; } = ""; }
            [Entity, Importable(false)] public partial class B { public Guid Id { get; set; } }
            [Entity, ImportKey(nameof(Id))] public partial class C { public Guid Id { get; set; } }
            """));
        run.AssertNoErrors();
        Assert.Empty(run.GeneratorDiagnostics);
        var text = string.Join("\n", run.Driver.GetRunResult().GeneratedTrees.Select(t => t.ToString()));
        Assert.Contains("ImportKeyIndex = 1,", text);
        Assert.Contains("ImportKeyIndex = 0,", text);
        Assert.Contains("Importable = false,", text);
    }
}
