using Keel.Tooling.Emit;

namespace Keel.AspNetCore.Tests;

/// <summary>
/// The TypeScript output committed for the sample UI (web/apps/sample/src/generated) must match the compiled model, otherwise the
/// UI compiles against stale types and schemas. Regenerate with <c>npm run generate -w @keel/sample</c> (see README.md).
/// </summary>
public sealed class GeneratedClientTests
{
    [Theory]
    [InlineData("keel.g.ts")]
    [InlineData("keel.model.g.json")]
    public void Committed_sample_output_matches_the_model(string file)
    {
        var path = Path.Combine(RepoRoot(), "web", "apps", "sample", "src", "generated", file);
        var expected = file.EndsWith(".ts", StringComparison.Ordinal) ? TypeScriptEmitter.Emit(ApiFixture.Registry) : ModelJsonEmitter.Emit(ApiFixture.Registry);
        Assert.True(File.Exists(path), $"Missing {path}.");
        Assert.True(Normalize(File.ReadAllText(path)) == Normalize(expected),
            $"{path} is out of date with the model. Run `npm run generate -w @keel/sample` in web/ and commit the result.");
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Keel.slnx"))) return dir.FullName;
        throw new InvalidOperationException("Keel.slnx not found above " + AppContext.BaseDirectory);
    }
}
