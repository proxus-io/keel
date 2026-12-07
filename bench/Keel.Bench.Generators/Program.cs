using System.Diagnostics;
using System.Globalization;
using Keel.Generators;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

// IDE-style generator timing: what the Keel generators cost inside a long-lived compiler/IDE process on a large module.
//   dotnet Keel.Bench.Generators.dll <module-dir> [--runs 30] [--edit Entities/Entity150.cs]
// Measures (each repeated --runs times after one discarded run; median / p95 / max in ms):
//   full      a fresh GeneratorDriver over the whole module (solution load, clean build, generator change)
//   no-op     the same driver re-run on an unchanged compilation (everything cached)
//   edit      one entity file changed (a member added/removed alternately) — a keystroke in an entity
//   unrelated a non-entity file changed (comment in Enums.cs) — a keystroke elsewhere in the project
var dir = args.Length > 0 ? Path.GetFullPath(args[0]) : throw new ArgumentException("usage: <module-dir> [--runs n] [--edit file]");
var runs = 30;
var edit = "Entities/Entity150.cs";
for (var i = 1; i + 1 < args.Length; i += 2)
{
    if (args[i] == "--runs") runs = int.Parse(args[i + 1], CultureInfo.InvariantCulture);
    else if (args[i] == "--edit") edit = args[i + 1];
}

var parse = new CSharpParseOptions(LanguageVersion.Preview);
var files = Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories)
    .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
    .Order(StringComparer.Ordinal).ToList();
var watch = Stopwatch.StartNew();
var trees = files.Select(f => CSharpSyntaxTree.ParseText(File.ReadAllText(f), parse, path: f)).ToList();
trees.Insert(0, CSharpSyntaxTree.ParseText(
    "global using System; global using System.Collections.Generic; global using System.IO; global using System.Linq; " +
    "global using System.Net.Http; global using System.Threading; global using System.Threading.Tasks;", parse, path: "GlobalUsings.g.cs"));
var parseMs = watch.Elapsed.TotalMilliseconds;

var runtimeDir = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
    .Where(p => string.Equals(Path.GetDirectoryName(p), runtimeDir, StringComparison.Ordinal))
    .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
    .Append(MetadataReference.CreateFromFile(typeof(Keel.EntityAttribute).Assembly.Location)).ToList();
var compilation = CSharpCompilation.Create("Synthetic.Model", trees, references,
    new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

GeneratorDriver NewDriver() => CSharpGeneratorDriver.Create(
    [new EntityGenerator().AsSourceGenerator(), new ModuleGenerator().AsSourceGenerator(), new HostGenerator().AsSourceGenerator()],
    parseOptions: parse, driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: false));

// First run in the process: includes JIT of Roslyn's driver and the generators (a cold compiler server).
watch.Restart();
var driver = NewDriver().RunGeneratorsAndUpdateCompilation(compilation, out var output, out var generatorDiagnostics);
var coldMs = watch.Elapsed.TotalMilliseconds;
var result = driver.GetRunResult();
var errors = generatorDiagnostics.Concat(output.GetDiagnostics()).Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
var entityFiles = files.Count(f => f.Contains($"{Path.DirectorySeparatorChar}Entities{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
Console.WriteLine($"module: {dir}");
Console.WriteLine($"  {files.Count} source files ({entityFiles} entities), parse {parseMs:F0} ms; generated {result.GeneratedTrees.Length} files, " +
                  $"{result.GeneratedTrees.Sum(t => t.Length) / 1024} KiB; errors after generation: {errors.Count}");
foreach (var e in errors.Take(5)) Console.WriteLine("  " + e);
Console.WriteLine($"  cold first run (incl. JIT): {coldMs:F1} ms");

Report("full (fresh driver)", Time(runs, _ => NewDriver().RunGenerators(compilation)), NewDriver().RunGenerators(compilation));
Report("no-op (cached)", Time(runs, _ => driver = driver.RunGenerators(compilation)), driver);

var editPath = Path.GetFullPath(Path.Combine(dir, edit));
var editTree = trees.Single(t => t.FilePath == editPath);
var original = editTree.ToString();
var marker = original.LastIndexOf('}');
var changed = original[..marker] + "    public int BenchExtra { get; set; }\n" + original[marker..];
var editA = CSharpSyntaxTree.ParseText(changed, parse, path: editPath);
var current = compilation;
var currentTree = editTree;
driver = driver.RunGenerators(current);
Report($"edit one entity ({edit})", Time(runs, i =>
{
    var next = i % 2 == 0 ? editA : CSharpSyntaxTree.ParseText(original, parse, path: editPath);
    current = current.ReplaceSyntaxTree(currentTree, next);
    currentTree = next;
    driver = driver.RunGenerators(current);
}), driver);

var enumsPath = Path.Combine(dir, "Enums.cs");
var enumsTree = current.SyntaxTrees.Single(t => t.FilePath == enumsPath);
Report("edit unrelated file (Enums.cs comment)", Time(runs, i =>
{
    var next = CSharpSyntaxTree.ParseText(File.ReadAllText(enumsPath) + $"\n// edit {i}\n", parse, path: enumsPath);
    current = current.ReplaceSyntaxTree(enumsTree, next);
    enumsTree = next;
    driver = driver.RunGenerators(current);
}), driver);
return errors.Count == 0 ? 0 : 1;

static double[] Time(int runs, Action<int> action)
{
    action(-1); // discarded warm run
    var samples = new double[runs];
    for (var i = 0; i < runs; i++)
    {
        var start = Stopwatch.GetTimestamp();
        action(i);
        samples[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }
    Array.Sort(samples);
    return samples;
}

static void Report(string label, double[] sorted, GeneratorDriver last)
{
    double P(double q) => sorted[Math.Clamp((int)Math.Ceiling(q * sorted.Length) - 1, 0, sorted.Length - 1)];
    var timing = last.GetTimingInfo();
    var perGenerator = string.Join(", ", timing.GeneratorTimes.Select(g =>
        $"{g.Generator.GetGeneratorType().Name} {g.ElapsedTime.TotalMilliseconds:F2}"));
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
        $"  {label,-48} median {P(0.5),8:F2} ms  p95 {P(0.95),8:F2} ms  max {sorted[^1],8:F2} ms   (last run per generator: {perGenerator})"));
}
