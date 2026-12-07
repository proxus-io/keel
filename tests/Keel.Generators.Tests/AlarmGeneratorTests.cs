using Microsoft.CodeAnalysis;

namespace Keel.Generators.Tests;

/// <summary>[Alarm]: the emitted rule descriptors and the rules of KEEL045.</summary>
public sealed class AlarmGeneratorTests
{
    private const string Module = """[assembly: Keel.KeelModule("Test")]""";
    private const string Machine = "[Entity] public partial class Machine { public Guid Id { get; set; } public string Name { get; set; } = \"\"; } ";
    private const string ReadingMembers = "public Guid MachineId { get; set; } public string Code { get; set; } = \"\"; public double Temp { get; set; } " +
        "public int Count { get; set; } public DateTimeOffset At { get; set; } ";
    private const string Scope = "Scope = nameof(R.MachineId), ScopeEntity = typeof(Machine)";

    private static string Reading(string alarms) => Machine + "[Telemetry(\"At\"), " + alarms + "] public partial class R { " + ReadingMembers + "}";

    private static string Order(string alarms) => "[Entity(DisplayMember = nameof(O.Title)), " + alarms + "] public partial class O { " +
        "public Guid Id { get; set; } public string Title { get; set; } = \"\"; public DateOnly? DueOn { get; set; } public bool Done { get; set; } }";

    private const string Overdue = "Criteria = \"\"\"{\"field\":\"DueOn\",\"op\":\"lt\",\"var\":\"today\"}\"\"\"";

    public static TheoryData<string> Cases => new()
    {
        // Names and conditions.
        Reading($"Alarm(\"not valid\", AlarmCondition.Above, Member = nameof(R.Temp), High = 1, {Scope})"),
        Reading($"Alarm(\"A\", AlarmCondition.Above, Member = nameof(R.Temp), High = 1, {Scope}), Alarm(\"A\", AlarmCondition.NoData, StaleSeconds = 60, {Scope})"),
        Reading($"Alarm(\"A\", AlarmCondition.Criteria, {Overdue}, {Scope})"),
        // Scope.
        Reading("Alarm(\"A\", AlarmCondition.Above, Member = nameof(R.Temp), High = 1)"),
        Reading("Alarm(\"A\", AlarmCondition.Above, Member = nameof(R.Temp), High = 1, Scope = nameof(R.Code), ScopeEntity = typeof(Machine))"),
        Reading("Alarm(\"A\", AlarmCondition.Above, Member = nameof(R.Temp), High = 1, Scope = nameof(R.MachineId), ScopeEntity = typeof(string))"),
        // Member and limits.
        Reading($"Alarm(\"A\", AlarmCondition.Above, High = 1, {Scope})"),
        Reading($"Alarm(\"A\", AlarmCondition.Above, Member = nameof(R.Code), High = 1, {Scope})"),
        Reading($"Alarm(\"A\", AlarmCondition.Above, Member = nameof(R.At), High = 1, {Scope})"),
        Reading($"Alarm(\"A\", AlarmCondition.Above, Member = nameof(R.Temp), {Scope})"),
        Reading($"Alarm(\"A\", AlarmCondition.Above, Member = nameof(R.Temp), High = 1, Low = 0, {Scope})"),
        Reading($"Alarm(\"A\", AlarmCondition.Below, Member = nameof(R.Temp), High = 1, {Scope})"),
        Reading($"Alarm(\"A\", AlarmCondition.OutsideRange, Member = nameof(R.Temp), Low = 5, High = 1, {Scope})"),
        Reading($"Alarm(\"A\", AlarmCondition.RateOfChange, Member = nameof(R.Temp), High = -1, {Scope})"),
        Reading($"Alarm(\"A\", AlarmCondition.Above, Member = nameof(R.Temp), High = double.PositiveInfinity, {Scope})"),
        Reading($"Alarm(\"A\", AlarmCondition.Above, Member = nameof(R.Temp), High = 1, Deadband = -1, {Scope})"),
        Reading($"Alarm(\"A\", AlarmCondition.Above, Member = nameof(R.Temp), High = 1, OnDelaySeconds = 86401, {Scope})"),
        Reading($"Alarm(\"A\", AlarmCondition.Above, Member = nameof(R.Temp), High = 1, BucketSeconds = 5, {Scope})"),
        Reading($"Alarm(\"A\", AlarmCondition.Above, Member = nameof(R.Temp), High = 1, Aggregate = TrendAggregate.Sum, {Scope})"),
        Reading($"Alarm(\"A\", AlarmCondition.Above, Member = nameof(R.Temp), High = 1, StaleSeconds = 60, {Scope})"),
        // No data.
        Reading($"Alarm(\"A\", AlarmCondition.NoData, {Scope})"),
        Reading($"Alarm(\"A\", AlarmCondition.NoData, StaleSeconds = 30, {Scope})"),
        Reading($"Alarm(\"A\", AlarmCondition.NoData, StaleSeconds = 60, Member = nameof(R.Temp), {Scope})"),
        // Messages, captions, roles.
        Reading($"Alarm(\"A\", AlarmCondition.Above, Member = nameof(R.Temp), High = 1, Message = \"{{nope}}\", {Scope})"),
        Reading($"Alarm(\"A\", AlarmCondition.Above, Member = nameof(R.Temp), High = 1, Message = \"\", {Scope})"),
        Reading($"Alarm(\"A\", AlarmCondition.Above, Member = nameof(R.Temp), High = 1, Message = \"{new string('x', 301)}\", {Scope})"),
        Reading($"Alarm(\"A\", AlarmCondition.Above, Member = nameof(R.Temp), High = 1, Roles = [\"Op\", \"Op\"], {Scope})"),
        Reading($"Alarm(\"A\", AlarmCondition.Above, Member = nameof(R.Temp), High = 1, Roles = [\"\"], {Scope})"),
        Reading($"Alarm(\"A\", AlarmCondition.Above, Member = nameof(R.Temp), High = 1, Severity = (AlarmSeverity)7, {Scope})"),
        // Entity rules.
        Order("Alarm(\"Late\", AlarmCondition.Above)"),
        Order("Alarm(\"Late\", AlarmCondition.Criteria)"),
        Order("Alarm(\"Late\", AlarmCondition.Criteria, Criteria = \"\"\"{\"field\":\"Nope\",\"op\":\"isNull\"}\"\"\")"),
        Order("Alarm(\"Late\", AlarmCondition.Criteria, Criteria = \"not json\")"),
        Order($"Alarm(\"Late\", AlarmCondition.Criteria, {Overdue}, OnDelaySeconds = 10)"),
        Order($"Alarm(\"Late\", AlarmCondition.Criteria, {Overdue}, Message = \"{{Nope}} is late\")"),
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Reports_KEEL045(string source)
    {
        var run = GeneratorHarness.Run(GeneratorHarness.Compile(Module, "using Keel;\n" + source));
        Assert.Contains("KEEL045", run.GeneratorDiagnostics.Select(d => d.Id));
        Assert.All(run.GeneratorDiagnostics.Where(d => d.Id == "KEEL045"), d =>
        {
            Assert.Equal(DiagnosticSeverity.Error, d.Severity);
            Assert.NotEqual(Location.None, d.Location);
        });
    }

    [Fact]
    public void ParametersObject_CannotDeclareAnAlarm()
    {
        var run = GeneratorHarness.Run(GeneratorHarness.Compile(Module,
            "using Keel;\n[ParametersObject, Alarm(\"A\", AlarmCondition.Criteria)] public partial class Q { public int N { get; set; } }"));
        Assert.Contains("KEEL045", run.GeneratorDiagnostics.Select(d => d.Id));
    }

    [Fact]
    public void ValidRules_EmitTheDescriptors()
    {
        var source = "using Keel;\n" + Reading(
            $"Alarm(\"Hot\", AlarmCondition.Above, Member = nameof(R.Temp), High = 80.5, Deadband = 0.5, OnDelaySeconds = 120, {Scope}, " +
            "Severity = AlarmSeverity.Critical, Message = \"{value} on {scope}\", Roles = [\"Operator\"]), " +
            $"Alarm(\"Silent\", AlarmCondition.NoData, StaleSeconds = 900, StaleReference = AlarmStaleReference.Fleet, {Scope})") +
            Order($"Alarm(\"Late\", AlarmCondition.Criteria, {Overdue}, Message = \"{{Title}} is late\")");
        var run = GeneratorHarness.Run(GeneratorHarness.Compile(Module, source));
        run.AssertNoErrors();
        Assert.Empty(run.GeneratorDiagnostics);
        var trees = run.Driver.GetRunResult().GeneratedTrees;
        var r = trees.Single(x => Path.GetFileName(x.FilePath) == "R.g.cs").ToString();
        Assert.Contains("""Id = "Test.R.Hot", Name = "Hot", EntityId = "Test.R", Caption = "Hot", Condition = global::Keel.AlarmCondition.Above, Severity = global::Keel.AlarmSeverity.Critical, Message = "{value} on {scope}", Roles = ["Operator"], Member = 2, High = 80.5d, Low = null, Deadband = 0.5d, OnDelaySeconds = 120, BucketSeconds = 60, Aggregate = global::Keel.TrendAggregate.Avg""", r);
        Assert.Contains("""Scope = 0, ScopeEntityId = "Test.Machine", Criteria = null""", r);
        Assert.Contains("""Condition = global::Keel.AlarmCondition.NoData""", r);
        Assert.Contains("""StaleSeconds = 900, StaleReference = global::Keel.AlarmStaleReference.Fleet""", r);
        var o = trees.Single(x => Path.GetFileName(x.FilePath) == "O.g.cs").ToString();
        Assert.Contains("""Id = "Test.O.Late", Name = "Late", EntityId = "Test.O", Caption = "Late", Condition = global::Keel.AlarmCondition.Criteria""", o);
        Assert.Contains("""Scope = -1, ScopeEntityId = "Test.O", Criteria = "{\"field\":\"DueOn\",\"op\":\"lt\",\"var\":\"today\"}" }""", o);
    }
}
