using System.Globalization;
using System.Text.RegularExpressions;
using Keel.Runtime.Text;
using Keel.Tests.Shared;

namespace Keel.Runtime.Tests;

/// <summary>KeelText against the shared fold vectors, and the TypeScript port's table (keelText.ts) against KeelText for every code point.</summary>
public sealed partial class KeelTextVectorTests
{
    [Fact]
    public void Fold_matches_the_shared_vectors()
    {
        foreach (var (input, expected) in FoldVectors.Fold()) Assert.Equal(expected, KeelText.Fold(input));
        foreach (var (value, pattern, op, expected) in FoldVectors.Match())
        {
            var actual = op switch
            {
                "contains" => KeelText.Contains(value, pattern),
                "startsWith" => KeelText.StartsWith(value, pattern),
                _ => KeelText.EndsWith(value, pattern),
            };
            Assert.True(expected == actual, $"{value} {op} {pattern}: expected {expected}");
        }
    }

    [Fact]
    public void TypeScript_fold_table_matches_KeelText_for_every_code_point()
    {
        var source = File.ReadAllText(Path.Combine(FoldVectors.RepoRoot(), "web", "packages", "keel-react", "src", "api", "keelText.ts"));
        const string marker = "new Int32Array([";
        var start = source.IndexOf(marker, StringComparison.Ordinal) + marker.Length;
        var body = source[start..source.IndexOf("])", start, StringComparison.Ordinal)];
        var runs = Number().Matches(body).Select(m => int.Parse(m.Value, CultureInfo.InvariantCulture)).ToArray();
        Assert.Equal(0, runs.Length % 4);
        for (var cp = 0x80; cp <= 0x10FFFF; cp++)
        {
            if (cp is >= 0xD800 and <= 0xDFFF) continue;
            var ts = cp;
            for (var i = 0; i < runs.Length; i += 4)
                if (cp >= runs[i] && cp <= runs[i + 1] && (cp - runs[i]) % runs[i + 2] == 0) { ts = cp + runs[i + 3]; break; }
            if (ts != KeelText.Fold(cp)) Assert.Fail($"U+{cp:X4}: keelText.ts U+{ts:X4}, KeelText U+{KeelText.Fold(cp):X4}");
        }
    }

    [GeneratedRegex(@"-?\d+")]
    private static partial Regex Number();
}
