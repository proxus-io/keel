using System.Collections;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Keel.Generators.Tests;

/// <summary>
/// Incremental correctness: an unrelated edit must leave every tracked step Cached/Unchanged, and no pipeline
/// output may hold Roslyn symbols, syntax or compilations (which would defeat caching and leak memory).
/// </summary>
public sealed class CacheabilityTests
{
    private static readonly string[] AllTrackingNames =
    [
        TrackingNames.ModuleName, TrackingNames.ModuleInfo, TrackingNames.ParsedEntities, TrackingNames.ParsedTelemetry,
        TrackingNames.ResolvedEntities, TrackingNames.ResolvedTelemetry, TrackingNames.EntityModels, TrackingNames.TelemetryModels,
        TrackingNames.EntityRefs, TrackingNames.Roles, TrackingNames.Manifest, TrackingNames.Host,
        TrackingNames.ParsedParameters, TrackingNames.ResolvedParameters, TrackingNames.ParametersModels,
        TrackingNames.Logic, TrackingNames.Actions, TrackingNames.Views, TrackingNames.StateMachines,
    ];

    private static CSharpCompilation Model() => GeneratorHarness.Compile(TestSources.InventoryModule, TestSources.Category,
        TestSources.Order, TestSources.Reading, TestSources.Roles, TestSources.Logic, "[assembly: Keel.KeelHost]");

    [Theory]
    [InlineData(typeof(EntityGenerator))]
    [InlineData(typeof(ModuleGenerator))]
    [InlineData(typeof(HostGenerator))]
    public void UnrelatedEdit_KeepsAllStepsCached(Type generatorType)
    {
        var generator = (IIncrementalGenerator)Activator.CreateInstance(generatorType)!;
        var compilation = Model();
        var driver = GeneratorHarness.CreateDriver(generator).RunGenerators(compilation, TestContext.Current.CancellationToken);
        var first = driver.GetRunResult().Results.Single();
        Assert.NotEmpty(first.GeneratedSources);

        var edited = compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText(
            "namespace Demo.Other; public class Unrelated { public int X => 42; }", GeneratorHarness.ParseOptions, path: "Unrelated.cs", cancellationToken: TestContext.Current.CancellationToken));
        driver = driver.RunGenerators(edited, TestContext.Current.CancellationToken);
        var second = driver.GetRunResult().Results.Single();

        var tracked = AllTrackingNames.Where(second.TrackedSteps.ContainsKey).ToList();
        Assert.NotEmpty(tracked);
        foreach (var name in tracked)
        {
            foreach (var step in second.TrackedSteps[name])
                foreach (var (_, reason) in step.Outputs)
                    Assert.True(reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged,
                        $"Step '{name}' of {generatorType.Name} re-ran with reason {reason}.");
        }
        foreach (var output in second.TrackedOutputSteps.SelectMany(kv => kv.Value).SelectMany(s => s.Outputs))
            Assert.True(output.Reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged);
    }

    [Fact]
    public void EntityEdit_RegeneratesOnlyThatEntity()
    {
        var compilation = Model();
        var driver = GeneratorHarness.CreateDriver(new EntityGenerator()).RunGenerators(compilation, TestContext.Current.CancellationToken);
        var orderTree = compilation.SyntaxTrees.Single(t => t.ToString().Contains("partial class Order"));
        var changed = orderTree.WithChangedText(Microsoft.CodeAnalysis.Text.SourceText.From(
            orderTree.ToString().Replace("public bool Paid { get; set; }", "public bool Paid { get; set; }\n    public int Extra2 { get; set; }")));
        driver = driver.RunGenerators(compilation.ReplaceSyntaxTree(orderTree, changed), TestContext.Current.CancellationToken);

        var models = driver.GetRunResult().Results.Single().TrackedSteps[TrackingNames.EntityModels]
            .SelectMany(s => s.Outputs).ToList();
        Assert.Single(models, o => o.Reason == IncrementalStepRunReason.Modified);
        Assert.Contains(models, o => o.Reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged);
    }

    [Fact]
    public void PipelineOutputs_HoldNoRoslynObjects()
    {
        var driver = GeneratorHarness.CreateDriver(GeneratorHarness.AllGenerators).RunGenerators(Model(), TestContext.Current.CancellationToken);
        foreach (var result in driver.GetRunResult().Results)
            foreach (var (name, steps) in result.TrackedSteps.Where(kv => AllTrackingNames.Contains(kv.Key)))
                foreach (var step in steps)
                    foreach (var (value, _) in step.Outputs)
                        AssertNoRoslynObjects(value, name, new HashSet<object>(ReferenceEqualityComparer.Instance));
    }

    private static void AssertNoRoslynObjects(object? value, string step, HashSet<object> seen)
    {
        if (value is null || value is string || value.GetType().IsPrimitive || value.GetType().IsEnum) return;
        Assert.False(value is ISymbol or SyntaxNode or Compilation or SemanticModel or SyntaxTree,
            $"Step '{step}' output holds a {value.GetType().Name}.");
        if (!value.GetType().IsValueType && !seen.Add(value)) return;
        if (value is IEnumerable sequence)
        {
            foreach (var item in sequence) AssertNoRoslynObjects(item, step, seen);
            if (value.GetType().IsArray) return;
        }
        var type = value.GetType();
        if (type.Namespace?.StartsWith("Microsoft.CodeAnalysis.Text", StringComparison.Ordinal) == true) return;
        foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            AssertNoRoslynObjects(field.GetValue(value), step, seen);
    }
}
