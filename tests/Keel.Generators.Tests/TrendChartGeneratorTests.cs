using Microsoft.CodeAnalysis;

namespace Keel.Generators.Tests;

/// <summary>[TrendChart] and [Member(Unit)]: the emitted descriptor metadata and the rules of KEEL038.</summary>
public sealed class TrendChartGeneratorTests
{
    private const string Module = """[assembly: Keel.KeelModule("Test")]""";
    private const string Members = "public Guid MachineId { get; set; } public string Kind { get; set; } = \"\"; public double Temp { get; set; } " +
        "public decimal Load { get; set; } public bool On { get; set; } public DateTimeOffset At { get; set; } ";
    private const string Machine = "[Entity] public partial class Machine { public Guid Id { get; set; } public string Name { get; set; } = \"\"; } ";

    private static string Telemetry(string chart) => Machine + "[Telemetry(\"At\"), " + chart + "] public partial class R { " + Members + "}";

    public static TheoryData<string> Cases => new()
    {
        // Not telemetry.
        "[Entity, TrendChart(\"T\", \"Name\")] public partial class E { public Guid Id { get; set; } public double Name { get; set; } }",
        // Name.
        Telemetry("TrendChart(\"not valid\", nameof(R.Temp))"),
        Telemetry("TrendChart(\"T\", nameof(R.Temp)), TrendChart(\"T\", nameof(R.Load))"),
        // Members.
        Telemetry("TrendChart(\"T\")"),
        Telemetry("TrendChart(\"T\", \"Nope\")"),
        Telemetry("TrendChart(\"T\", nameof(R.Temp), nameof(R.Temp))"),
        Telemetry("TrendChart(\"T\", nameof(R.Kind))"),
        Telemetry("TrendChart(\"T\", nameof(R.On))"),
        // SplitBy.
        Telemetry("TrendChart(\"T\", nameof(R.Temp), SplitBy = \"Nope\")"),
        Telemetry("TrendChart(\"T\", nameof(R.Temp), SplitBy = nameof(R.At))"),
        Telemetry("TrendChart(\"T\", nameof(R.Temp), SplitBy = nameof(R.Load))"),
        // Scope.
        Telemetry("TrendChart(\"T\", nameof(R.Temp), Scope = nameof(R.MachineId))"),
        Telemetry("TrendChart(\"T\", nameof(R.Temp), ScopeEntity = typeof(Machine))"),
        Telemetry("TrendChart(\"T\", nameof(R.Temp), Scope = nameof(R.Kind), ScopeEntity = typeof(Machine))"),
        Telemetry("TrendChart(\"T\", nameof(R.Temp), Scope = nameof(R.MachineId), ScopeEntity = typeof(string))"),
        // Default range.
        Telemetry("TrendChart(\"T\", nameof(R.Temp), DefaultRange = \"2d\")"),
        // Units (any entity).
        "[Entity] public partial class U { public Guid Id { get; set; } [Member(Unit = \"\")] public double V { get; set; } }",
        "[Entity] public partial class U { public Guid Id { get; set; } [Member(Unit = \"12345678901234567\")] public double V { get; set; } }",
        "[Entity] public partial class U { public Guid Id { get; set; } [Member(Unit = \"a\\nb\")] public double V { get; set; } }",
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Reports_KEEL038(string source)
    {
        var run = GeneratorHarness.Run(GeneratorHarness.Compile(Module, "using Keel;\n" + source));
        Assert.Contains("KEEL038", run.GeneratorDiagnostics.Select(d => d.Id));
        Assert.All(run.GeneratorDiagnostics.Where(d => d.Id == "KEEL038"), d =>
        {
            Assert.Equal(DiagnosticSeverity.Error, d.Severity);
            Assert.NotEqual(Location.None, d.Location);
        });
    }

    [Fact]
    public void ValidChart_EmitsTheDescriptor_AndUnits()
    {
        var source = "using Keel;\n" + Machine + """
            [Telemetry("At")]
            [TrendChart("Climate", nameof(Temp), nameof(Load), Caption = "Climate (all)", Aggregate = TrendAggregate.Max, Envelope = false,
                SplitBy = nameof(Kind), Scope = nameof(MachineId), ScopeEntity = typeof(Machine), DefaultRange = "7d")]
            [TrendChart("Plain", nameof(Temp))]
            public partial class R
            {
                public Guid MachineId { get; set; }
                public string Kind { get; set; } = "";
                [Member(Unit = "°C")] public double Temp { get; set; }
                public decimal Load { get; set; }
                public bool On { get; set; }
                public DateTimeOffset At { get; set; }
            }
            """;
        var run = GeneratorHarness.Run(GeneratorHarness.Compile(Module, source));
        run.AssertNoErrors();
        Assert.Empty(run.GeneratorDiagnostics);
        var r = run.Driver.GetRunResult().GeneratedTrees.Single(t => Path.GetFileName(t.FilePath) == "R.g.cs").ToString();
        Assert.Contains("""new global::Keel.Metadata.TrendChartDescriptor { Name = "Climate", Caption = "Climate (all)", Members = [2, 3], Aggregate = global::Keel.TrendAggregate.Max, Envelope = false, SplitBy = 1, Scope = 0, ScopeEntityId = "Test.Machine", DefaultRange = "7d" },""", r);
        Assert.Contains("""new global::Keel.Metadata.TrendChartDescriptor { Name = "Plain", Caption = "Plain", Members = [2], Aggregate = global::Keel.TrendAggregate.Avg, Envelope = true, SplitBy = -1, Scope = -1, ScopeEntityId = null, DefaultRange = "24h" },""", r);
        Assert.Contains("Unit = \"°C\",", r);
    }

    [Fact]
    public void SampleSensorReading_DeclaresTheValuesChart()
    {
        var chart = Assert.Single(Sample.Telemetry.SensorReading.Descriptor.TrendCharts);
        Assert.Equal("Values", chart.Name);
        Assert.Equal(Sample.Telemetry.Device.EntityId, chart.ScopeEntityId);
        Assert.Equal("Metric", Sample.Telemetry.SensorReading.Descriptor.Members[chart.SplitBy].Name);
    }
}
