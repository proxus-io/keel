using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Keel.Generators.Tests;

/// <summary>Builds in-memory compilations against the shared framework + Keel.Abstractions and runs the generators.</summary>
internal static class GeneratorHarness
{
    public static readonly CSharpParseOptions ParseOptions = new(LanguageVersion.Preview);

    private static readonly Lazy<MetadataReference[]> s_references = new(() =>
    {
        var runtimeDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        var trusted = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator);
        return
        [
            .. trusted.Where(p => string.Equals(Path.GetDirectoryName(p), runtimeDirectory, StringComparison.Ordinal))
                .Select(p => MetadataReference.CreateFromFile(p)),
            MetadataReference.CreateFromFile(typeof(Keel.EntityAttribute).Assembly.Location),
        ];
    });

    /// <summary>Mirrors the SDK's ImplicitUsings for test sources.</summary>
    private const string GlobalUsings = "global using System; global using System.Collections.Generic; global using System.Linq;";

    public static IIncrementalGenerator[] AllGenerators => [new EntityGenerator(), new ModuleGenerator(), new HostGenerator()];

    public static CSharpCompilation CompileAs(string assemblyName, IEnumerable<MetadataReference>? extraReferences, params string[] sources) =>
        CSharpCompilation.Create(
            assemblyName,
            sources.Prepend(GlobalUsings).Select((s, i) => CSharpSyntaxTree.ParseText(s, ParseOptions, path: $"{assemblyName}/Source{i}.cs")),
            [.. s_references.Value, .. extraReferences ?? []],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

    public static CSharpCompilation Compile(params string[] sources) => CompileAs("TestModule", null, sources);

    public static GeneratorDriver CreateDriver(params IIncrementalGenerator[] generators) =>
        CSharpGeneratorDriver.Create(
            [.. generators.Select(g => g.AsSourceGenerator())],
            parseOptions: ParseOptions,
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));

    public static RunOutput Run(Compilation compilation, params IIncrementalGenerator[] generators)
    {
        var driver = CreateDriver(generators.Length == 0 ? AllGenerators : generators)
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics, TestContext.Current.CancellationToken);
        return new RunOutput(driver, output, diagnostics);
    }

    /// <summary>Compiles a module (with generators) and returns its emitted image as a metadata reference.</summary>
    public static MetadataReference EmitModule(string assemblyName, IEnumerable<MetadataReference>? extraReferences, params string[] sources)
    {
        var run = Run(CompileAs(assemblyName, extraReferences, sources));
        run.AssertNoErrors();
        using var stream = new MemoryStream();
        var emit = run.Output.Emit(stream);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics));
        return MetadataReference.CreateFromImage(stream.ToArray());
    }
}

internal sealed record RunOutput(GeneratorDriver Driver, Compilation Output, ImmutableArray<Diagnostic> GeneratorDiagnostics)
{
    public IEnumerable<Diagnostic> Errors =>
        GeneratorDiagnostics.Concat(Output.GetDiagnostics()).Where(d => d.Severity == DiagnosticSeverity.Error);

    public void AssertNoErrors() => Assert.Empty(Errors.Select(d => d.ToString()));
}
