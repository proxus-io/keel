using Keel.Generated;
using Keel.Metadata;
using Keel.Tooling.Emit;

namespace DemoCenter.Tests;

/// <summary>The committed TypeScript output of the demo center (web/apps/demo-center/src/generated) matches the compiled model.
/// Regenerate with <c>npm run generate:demo</c> in web/.</summary>
public sealed class GeneratedClientTests
{
    [Theory]
    [InlineData("keel.g.ts")]
    [InlineData("keel.model.g.json")]
    public void Committed_demo_center_output_matches_the_model(string file)
    {
        var registry = new ModelRegistry(KeelModules.All);
        var path = Catalog.Repo($"web/apps/demo-center/src/generated/{file}");
        var expected = file.EndsWith(".ts", StringComparison.Ordinal) ? TypeScriptEmitter.Emit(registry) : ModelJsonEmitter.Emit(registry);
        Assert.True(File.Exists(path), $"Missing {path}.");
        Assert.True(File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal) == expected.Replace("\r\n", "\n", StringComparison.Ordinal),
            $"{path} is out of date. Run `npm run generate:demo` in web/.");
    }
}
