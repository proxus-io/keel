using System.Text;
using System.Text.RegularExpressions;

namespace Keel.Runtime.Tests.Semantic;

/// <summary>
/// A syntax sanity check of Turtle text (no RDF library): literals and IRIREFs are well formed and closed, brackets and parentheses balance,
/// every prefixed name uses a declared prefix, and every statement ends with " .".
/// </summary>
internal static partial class TurtleSanity
{
    public static void Check(string turtle)
    {
        var prefixes = PrefixLine().Matches(turtle).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        Assert.NotEmpty(prefixes);
        var stripped = new StringBuilder();
        var i = 0;
        while (i < turtle.Length)
        {
            var c = turtle[i];
            if (c == '#' && (i == 0 || turtle[i - 1] == '\n'))
            {
                while (i < turtle.Length && turtle[i] != '\n') i++;
                continue;
            }
            if (c == '"')
            {
                i++;
                while (i < turtle.Length && turtle[i] != '"')
                {
                    Assert.NotEqual('\n', turtle[i]); // a raw line break inside a short literal
                    i += turtle[i] == '\\' ? 2 : 1;
                }
                Assert.True(i < turtle.Length, "unterminated literal");
                stripped.Append("\"L\"");
                i++;
                continue;
            }
            if (c == '<')
            {
                var close = turtle.IndexOf('>', i);
                Assert.True(close > i, "unterminated IRI");
                var iri = turtle[(i + 1)..close];
                Assert.DoesNotContain(iri, ch => ch is ' ' or '"' or '{' or '}' or '|' or '^' or '`' or '\n');
                stripped.Append("<I>");
                i = close + 1;
                continue;
            }
            stripped.Append(c);
            i++;
        }
        var body = stripped.ToString();
        Assert.Equal(body.Count(c => c == '['), body.Count(c => c == ']'));
        Assert.Equal(body.Count(c => c == '('), body.Count(c => c == ')'));
        foreach (Match m in PrefixedName().Matches(body))
            Assert.True(prefixes.Contains(m.Groups[1].Value) || m.Groups[1].Value == "_", $"undeclared prefix '{m.Groups[1].Value}'");
        var statements = body.Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => !s.StartsWith("@prefix", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(statements);
        Assert.All(statements, s => Assert.EndsWith(" .", s));
    }

    [GeneratedRegex(@"^@prefix ([A-Za-z][A-Za-z0-9_-]*): <[^>]*> \.$", RegexOptions.Multiline)]
    private static partial Regex PrefixLine();

    [GeneratedRegex(@"(?<![A-Za-z0-9_:/-])([A-Za-z][A-Za-z0-9_-]*):(?=[A-Za-z0-9_])")]
    private static partial Regex PrefixedName();
}
