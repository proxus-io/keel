using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Keel.Generators.Tests;

/// <summary>Module translation files (<c>i18n/{locale}.json</c> AdditionalFiles): embedded as literals, KEEL028 on bad files, cacheable.</summary>
public sealed class TranslationTests
{
    private sealed class Text(string path, string content) : AdditionalText
    {
        public override string Path => path;
        public override SourceText GetText(CancellationToken cancellationToken = default) => SourceText.From(content);
    }

    private const string Module = """
        [assembly: Keel.KeelModule("Shop")]
        namespace Shop;
        [Keel.Entity] public partial class Item { public Guid Id { get; set; } public string Name { get; set; } = ""; }
        """;

    private static (GeneratorDriver Driver, Compilation Output, ImmutableArray<Diagnostic> Diagnostics) Run(params AdditionalText[] texts)
    {
        var driver = CSharpGeneratorDriver.Create(
            [new EntityGenerator().AsSourceGenerator(), new ModuleGenerator().AsSourceGenerator()],
            texts, GeneratorHarness.ParseOptions,
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));
        var run = driver.RunGeneratorsAndUpdateCompilation(GeneratorHarness.Compile(Module), out var output, out var diagnostics,
            TestContext.Current.CancellationToken);
        return (run, output, diagnostics);
    }

    private static string Manifest(Compilation output) =>
        output.SyntaxTrees.Single(t => t.FilePath.EndsWith("ShopModuleManifest.g.cs", StringComparison.Ordinal)).ToString();

    [Fact]
    public void TranslationFiles_AreEmbeddedInTheManifest_SortedByLocale()
    {
        var (_, output, diagnostics) = Run(
            new Text("/src/Shop/i18n/tr.json", """{"keelI18n":1,"messages":{"entity:Shop.Item":"Öğe","member:Shop.Item.Name":"Ad \"x\""}}"""),
            new Text("/src/Shop/i18n/de-AT.json", """{"keelI18n":1,"messages":{"entity:Shop.Item":"Artikel"}}"""),
            new Text("/src/Shop/other/tr.json", """not json, not a translation file"""));
        Assert.Empty(diagnostics);
        Assert.Empty(output.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error));
        var manifest = Manifest(output);
        Assert.Contains("global::Keel.I18n.TranslationSet> Translations { get; } =", manifest, StringComparison.Ordinal);
        Assert.Contains("new(\"member:Shop.Item.Name\", \"Ad \\\"x\\\"\"),", manifest, StringComparison.Ordinal);
        Assert.True(manifest.IndexOf("new(\"de-AT\",", StringComparison.Ordinal) < manifest.IndexOf("new(\"tr\",", StringComparison.Ordinal));
    }

    [Fact]
    public void NoTranslationFiles_LeaveTheManifestUnchanged() =>
        Assert.DoesNotContain("Translations", Manifest(Run().Output), StringComparison.Ordinal);

    [Theory]
    [InlineData("i18n/tr.json", """{"keelI18n":1,"messages":{"a":1}}""", "must be a string")]
    [InlineData("i18n/tr.json", """{"keelI18n":1,"messages":{"a":"x"}""", "malformed JSON")]
    [InlineData("i18n/turkish.json", """{"keelI18n":1,"messages":{}}""", "is not a locale")]
    [InlineData("i18n/TR.json", """{"keelI18n":1,"messages":{}}""", "is not a locale")]
    [InlineData("i18n/tr.json", """{"keelI18n":1,"messages":{"a":"x","a":"y"}}""", "duplicate key")]
    [InlineData("i18n/tr.json", """{"keelI18n":1,"messages":{"a":"{member"}}""", "unbalanced")]
    [InlineData("i18n/tr.json", """{"messages":{}}""", "needs")]
    public void InvalidFiles_AreKeel028(string path, string json, string reason)
    {
        var (_, output, diagnostics) = Run(new Text("/src/Shop/" + path, json));
        var d = Assert.Single(diagnostics);
        Assert.Equal("KEEL028", d.Id);
        Assert.Contains(reason, d.GetMessage(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        Assert.DoesNotContain("Translations", Manifest(output), StringComparison.Ordinal);
    }

    [Fact]
    public void UnrelatedEdit_KeepsTranslationStepsCached()
    {
        var (driver, _, _) = Run(new Text("/src/Shop/i18n/tr.json", """{"keelI18n":1,"messages":{"entity:Shop.Item":"Öğe"}}"""));
        var edited = GeneratorHarness.Compile(Module).AddSyntaxTrees(CSharpSyntaxTree.ParseText(
            "namespace Demo.Other; public class Unrelated { }", GeneratorHarness.ParseOptions, path: "Unrelated.cs",
            cancellationToken: TestContext.Current.CancellationToken));
        driver = driver.RunGenerators(GeneratorHarness.Compile(Module), TestContext.Current.CancellationToken)
            .RunGenerators(edited, TestContext.Current.CancellationToken);
        var steps = driver.GetRunResult().Results.SelectMany(r => r.TrackedSteps)
            .Where(kv => kv.Key is TrackingNames.Translations or TrackingNames.Manifest).SelectMany(kv => kv.Value).ToList();
        Assert.NotEmpty(steps);
        Assert.All(steps.SelectMany(s => s.Outputs), o => Assert.True(o.Reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged,
            $"re-ran with {o.Reason}"));
    }
}
