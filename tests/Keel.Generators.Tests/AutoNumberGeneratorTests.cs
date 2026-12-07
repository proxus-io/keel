using Microsoft.CodeAnalysis;

namespace Keel.Generators.Tests;

/// <summary>[AutoNumber]: the emitted descriptor (snapshot) and the rules KEEL032 (pattern) / KEEL033 (member).</summary>
public sealed class AutoNumberGeneratorTests
{
    private const string Module = """[assembly: Keel.KeelModule("Test")]""";
    private const string Id = "public Guid Id { get; set; } ";

    /// <summary>String pattern (yearly), int counter with an explicit scope, long counter, and a member numbered on a transition.</summary>
    public const string Documents = """
        using System.ComponentModel.DataAnnotations;
        using Keel;

        namespace Demo.Inventory;

        [Entity(DisplayMember = nameof(Number))]
        public partial class Invoice
        {
            public Guid Id { get; set; }

            [StringLength(20), AutoNumber("INV-{yyyy}-{0000}"), Unique]
            public string Number { get; set; } = "";

            [AutoNumber(Scope = "{yyyy}")]
            public int Sequence { get; private set; }

            [AutoNumber(Scope = "")]
            public long Global { get; set; }

            [StringLength(16), AutoNumber("PAY-{yy}{MM}-{000}", When = AutoNumberWhen.OnTransition, Transition = "Pay")]
            public string? PaymentNumber { get; set; }
        }
        """;

    public static TheoryData<string, string> Cases => new()
    {
        // KEEL032: the pattern.
        { "KEEL032", "[Entity] public partial class A { " + Id + "[AutoNumber] public string No { get; set; } = \"\"; }" },
        { "KEEL032", "[Entity] public partial class A { " + Id + "[AutoNumber(\"PO-{yyyy}\")] public string No { get; set; } = \"\"; }" },
        { "KEEL032", "[Entity] public partial class A { " + Id + "[AutoNumber(\"{0}-{00}\")] public string No { get; set; } = \"\"; }" },
        { "KEEL032", "[Entity] public partial class A { " + Id + "[AutoNumber(\"PO-{yyy}-{0}\")] public string No { get; set; } = \"\"; }" },
        { "KEEL032", "[Entity] public partial class A { " + Id + "[AutoNumber(\"PO-{0\")] public string No { get; set; } = \"\"; }" },
        { "KEEL032", "[Entity] public partial class A { " + Id + "[AutoNumber(\"PO}-{0}\")] public string No { get; set; } = \"\"; }" },
        { "KEEL032", "[Entity] public partial class A { " + Id + "[System.ComponentModel.DataAnnotations.StringLength(8), AutoNumber(\"PO-{yyyy}-{0000}\")] public string No { get; set; } = \"\"; }" },
        { "KEEL032", "[Entity] public partial class A { " + Id + "[AutoNumber(\"N{0}\")] public int No { get; set; } }" },
        { "KEEL032", "[Entity] public partial class A { " + Id + "[AutoNumber(\"PO-{0}\", Scope = \"{0}\")] public string No { get; set; } = \"\"; }" },
        { "KEEL032", "[Entity] public partial class A { " + Id + "[AutoNumber(Scope = \"{week}\")] public long No { get; set; } }" },
        // KEEL033: the member.
        { "KEEL033", "[Entity] public partial class A { " + Id + "[AutoNumber(\"PO-{0}\")] public decimal No { get; set; } }" },
        { "KEEL033", "[Entity] public partial class A { [AutoNumber(\"PO-{0}\")] public Guid Id { get; set; } }" },
        { "KEEL033", "[Entity] public partial class B { " + Id + "} [Entity] public partial class A { " + Id + "[Reference<B>, AutoNumber] public Guid BId { get; set; } }" },
        { "KEEL033", "[Entity] public partial class A { " + Id + "[File, AutoNumber] public Guid? Doc { get; set; } }" },
        { "KEEL033", "[Telemetry(\"At\")] public partial class T { public DateTimeOffset At { get; set; } [AutoNumber] public long No { get; set; } }" },
        { "KEEL033", "[Entity] public partial class A { " + Id + "[AutoNumber(\"PO-{0}\", When = AutoNumberWhen.OnTransition)] public string? No { get; set; } }" },
        { "KEEL033", "[Entity] public partial class A { " + Id + "[AutoNumber(\"PO-{0}\", Transition = \"Go\")] public string No { get; set; } = \"\"; }" },
        { "KEEL033", "[Entity] public partial class A { " + Id + "[AutoNumber(\"PO-{0}\", When = AutoNumberWhen.OnTransition, Transition = \"Go\")] public string No { get; set; } = \"\"; }" },
        { "KEEL033", "[Entity] public partial class A { " + Id + "[AutoNumber(\"PO-{0}\", When = AutoNumberWhen.OnTransition, Transition = \"not an id\")] public string? No { get; set; } }" },
        { "KEEL033", "[Entity] public partial class A { " + Id + "[AutoNumber(\"PO-{0}\")] public string No => \"x\"; }" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Reports(string id, string source)
    {
        var run = GeneratorHarness.Run(GeneratorHarness.Compile(Module, "using Keel;\n" + source));
        Assert.Contains(id, run.GeneratorDiagnostics.Select(d => d.Id));
        Assert.All(run.GeneratorDiagnostics.Where(d => d.Id == id), d =>
        {
            Assert.Equal(DiagnosticSeverity.Error, d.Severity);
            Assert.NotEqual(Location.None, d.Location);
            Assert.Contains("[AutoNumber]", d.GetMessage(System.Globalization.CultureInfo.InvariantCulture));
        });
    }

    [Fact]
    public void ValidMembers_HaveNoDiagnostics_AndAreReadOnly()
    {
        var run = GeneratorHarness.Run(GeneratorHarness.Compile(TestSources.InventoryModule, Documents));
        run.AssertNoErrors();
        Assert.Empty(run.GeneratorDiagnostics);
        var invoice = run.Driver.GetRunResult().GeneratedTrees.Single(t => t.FilePath.EndsWith("Demo.Inventory.Invoice.g.cs", StringComparison.Ordinal)).ToString();
        Assert.Contains("Assign = static (o, v) => ((global::Demo.Inventory.Invoice)o).Sequence = checked((int)(long)v),", invoice);
        Assert.Contains("When = global::Keel.AutoNumberWhen.OnTransition, Transition = \"Pay\",", invoice);
    }

    [Fact]
    public Task Snapshot()
    {
        var compilation = GeneratorHarness.Compile(TestSources.InventoryModule, Documents);
        GeneratorHarness.Run(compilation).AssertNoErrors();
        var run = GeneratorHarness.Run(compilation, new EntityGenerator());
        return Verify(run.Driver).UseDirectory("Snapshots");
    }
}
