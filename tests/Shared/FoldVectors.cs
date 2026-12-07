using System.Text.Json;

namespace Keel.Tests.Shared;

/// <summary>The shared case-fold vectors (<c>web/packages/keel-react/tests/fixtures/fold-vectors.json</c>), also checked by vitest.</summary>
internal static class FoldVectors
{
    public static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "Keel.slnx"))) return dir.FullName;
        throw new InvalidOperationException("Keel.slnx not found above " + AppContext.BaseDirectory);
    }

    private static JsonElement Root()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "web", "packages", "keel-react", "tests", "fixtures",
            "fold-vectors.json")));
        return doc.RootElement.Clone();
    }

    /// <summary>(input, expected fold).</summary>
    public static IReadOnlyList<(string Input, string Expected)> Fold() =>
        [.. Root().GetProperty("fold").EnumerateArray().Select(e => (e[0].GetString()!, e[1].GetString()!))];

    /// <summary>(value, pattern, op: contains|startsWith|endsWith, expected).</summary>
    public static IReadOnlyList<(string Value, string Pattern, string Op, bool Expected)> Match() =>
        [.. Root().GetProperty("match").EnumerateArray().Select(e => (e[0].GetString()!, e[1].GetString()!, e[2].GetString()!, e[3].GetBoolean()))];
}
