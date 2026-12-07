using Microsoft.CodeAnalysis;

namespace Keel.Generators.Tests;

/// <summary>[TimeSeries] / [TimeSeriesRollup] on entities: the emitted <c>TimeSeriesDescriptor</c>s and KEEL057–KEEL059.</summary>
public sealed class TimeSeriesGeneratorTests
{
    private const string Module = """[assembly: Keel.KeelModule("Test")]""";

    private const string Sample =
        "public enum Signal { Temperature, Power } " +
        "[Telemetry(nameof(At))] public partial class Reading { public Guid MachineId { get; set; } public string Metric { get; set; } = \"\"; " +
        "public Signal Kind { get; set; } [Member(Unit = \"°C\")] public double Value { get; set; } public long Count { get; set; } public DateTimeOffset At { get; set; } } ";

    private static string Machine(string attributes, string members = "") =>
        Sample + attributes + " [Entity] public partial class Machine { public Guid Id { get; set; } public string Name { get; set; } = \"\"; " + members + "}";

    private static RunOutput Run(string source) =>
        GeneratorHarness.Run(GeneratorHarness.Compile(Module, "using Keel;\n" + source));

    [Fact]
    public void Declarations_AreEmitted()
    {
        var run = Run(Machine(
            "[TimeSeries(\"Temperature\", typeof(Reading), nameof(Reading.Value), Key = nameof(Reading.MachineId), TagMember = nameof(Reading.Metric), " +
            "Tag = \"temp\", Unit = \"K\", Interpolation = SeriesInterpolation.Step, Aggregate = TrendAggregate.Max, Semantic = \"quantitykind:Temperature\", DefaultRange = \"7d\")] " +
            "[TimeSeries(\"Power\", typeof(Reading), nameof(Reading.Count), Key = nameof(Reading.MachineId), TagMember = nameof(Reading.Kind), Tag = nameof(Signal.Power))] " +
            "[TimeSeriesRollup(\"FleetTemperature\", \"feeds\", \"Temperature\", Caption = \"Fleet\")]"));
        run.AssertNoErrors();
        Assert.Empty(run.GeneratorDiagnostics);
        var code = run.Driver.GetRunResult().GeneratedTrees.Single(t => Path.GetFileName(t.FilePath) == "Machine.g.cs").ToString();
        Assert.Contains("""new global::Keel.Metadata.TimeSeriesDescriptor { Name = "Temperature", Caption = "Temperature", Interpolation = global::Keel.SeriesInterpolation.Step, Aggregate = global::Keel.TrendAggregate.Max, DefaultRange = "7d", SourceEntityId = "Test.Reading", ValueMember = "Value", KeyMember = "MachineId", TagMember = "Metric", Tag = "temp", Unit = "K", Semantic = new global::Keel.Metadata.SemanticDescriptor { Primary = new global::Keel.Metadata.SemanticIdDescriptor("http://qudt.org/vocab/quantitykind/Temperature", global::Keel.Metadata.SemanticScheme.Qudt) } },""", code);
        Assert.Contains("""Name = "Power", Caption = "Power", Interpolation = global::Keel.SeriesInterpolation.Linear, Aggregate = global::Keel.TrendAggregate.Avg, DefaultRange = "24h", SourceEntityId = "Test.Reading", ValueMember = "Count", KeyMember = "MachineId", TagMember = "Kind", Tag = "Power" },""", code);
        Assert.Contains("""Name = "FleetTemperature", Caption = "Fleet", Interpolation = global::Keel.SeriesInterpolation.Linear, Aggregate = global::Keel.TrendAggregate.Avg, DefaultRange = "24h", Rollup = new global::Keel.Metadata.TimeSeriesRollupDescriptor("feeds", "Temperature") },""", code);
    }

    private const string Bound = "typeof(Reading), nameof(Reading.Value), Key = nameof(Reading.MachineId)";

    public static TheoryData<string, string> Cases => new()
    {
        { "KEEL057", Machine($"[TimeSeries(\"T\", typeof(Machine), \"Name\", Key = \"Id\")]") },
        { "KEEL057", Machine("[TimeSeries(\"T\", typeof(Reading), nameof(Reading.Metric), Key = nameof(Reading.MachineId))]") },
        { "KEEL057", Machine("[TimeSeries(\"T\", typeof(Reading), \"Missing\", Key = nameof(Reading.MachineId))]") },
        { "KEEL057", Machine("[TimeSeries(\"T\", typeof(Reading), nameof(Reading.Value))]") },
        { "KEEL057", Machine("[TimeSeries(\"T\", typeof(Reading), nameof(Reading.Value), Key = nameof(Reading.Metric))]") },
        { "KEEL057", Machine($"[TimeSeries(\"T\", {Bound}, TagMember = nameof(Reading.Metric))]") },
        { "KEEL057", Machine($"[TimeSeries(\"T\", {Bound}, TagMember = nameof(Reading.Value), Tag = \"x\")]") },
        { "KEEL057", Machine($"[TimeSeries(\"T\", {Bound}, TagMember = nameof(Reading.Kind), Tag = \"Pressure\")]") },
        { "KEEL057", Machine($"[TimeSeries(\"T\", {Bound}, Unit = \"\")]") },
        { "KEEL057", Machine($"[TimeSeries(\"T\", {Bound}, DefaultRange = \"2h\")]") },
        { "KEEL057", Sample + $"[TimeSeries(\"T\", {Bound})] [Telemetry(nameof(At))] public partial class Other {{ public Guid MachineId {{ get; set; }} public DateTimeOffset At {{ get; set; }} }}" },
        { "KEEL058", Machine("[TimeSeriesRollup(\"R\", \"feeds by\", \"Temperature\")]") },
        { "KEEL058", Machine("[TimeSeriesRollup(\"R\", \"feeds\", \"\")]") },
        { "KEEL059", Machine($"[TimeSeries(\"1T\", {Bound})]") },
        { "KEEL059", Machine($"[TimeSeries(\"T\", {Bound})] [TimeSeries(\"T\", {Bound})]") },
        { "KEEL059", Machine($"[TimeSeries(\"Name\", {Bound})]") },
        { "KEEL059", Machine($"[TimeSeriesRollup(\"Name\", \"feeds\", \"T\")]") },
        { "KEEL050", Machine($"[TimeSeries(\"T\", {Bound}, Semantic = \"not an id\")]") },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Reports(string id, string source)
    {
        var run = Run(source);
        Assert.True(run.GeneratorDiagnostics.Any(d => d.Id == id),
            string.Join("; ", run.GeneratorDiagnostics.Concat(run.Output.GetDiagnostics(TestContext.Current.CancellationToken)).Select(d => d.ToString())));
        Assert.All(run.GeneratorDiagnostics.Where(d => d.Id == id), d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
    }
}
