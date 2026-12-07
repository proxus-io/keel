using System.Text.RegularExpressions;

namespace DemoCenter.Tests;

/// <summary>Demo region markers (same syntax as web/apps/demo-center/src/code/regions.ts).</summary>
public static partial class Regions
{
    [GeneratedRegex(@"^\s*(?://\s*)?#region\s+demo:([\w.-]+)\s*$")]
    private static partial Regex Start();

    [GeneratedRegex(@"^\s*(?://\s*)?#region\b")]
    private static partial Regex AnyStart();

    [GeneratedRegex(@"^\s*(?://\s*)?#endregion\b")]
    private static partial Regex End();

    public static IReadOnlyList<string> Names(string text) =>
        text.Split('\n').Select(l => Start().Match(l.TrimEnd('\r'))).Where(m => m.Success).Select(m => m.Groups[1].Value).ToList();

    public static bool Balanced(string text)
    {
        var depth = 0;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (AnyStart().IsMatch(line)) depth++;
            else if (End().IsMatch(line) && --depth < 0) return false;
        }
        return depth == 0;
    }
}
