using System.Globalization;
using System.Text;

namespace Keel.Runtime.Dashboards.Expressions;

internal enum ExprTokenKind : byte { End, Number, String, Ident, Keyword, Ref, Field, Op }

/// <summary>A token: <see cref="Text"/> is the operator / identifier / keyword, <see cref="Value"/> the decoded string, field or ref field.</summary>
internal readonly record struct ExprToken(ExprTokenKind Kind, int At, int Length, string Text, string? Value = null, double Number = 0)
{
    public bool Is(ExprTokenKind kind, string text) => Kind == kind && string.Equals(Text, text, StringComparison.Ordinal);
    public bool IsOp(string op) => Is(ExprTokenKind.Op, op);
    public bool IsKeyword(string keyword) => Is(ExprTokenKind.Keyword, keyword);
}

/// <summary>A syntax error found while lexing or parsing (caught by <see cref="ExprParser"/>).</summary>
internal sealed class ExprSyntaxException(ExprError error) : Exception(error.Message)
{
    public ExprError Error { get; } = error;
}

/// <summary>
/// Tokens of a dashboard expression, produced on demand (the parser asks for the next token only when it needs it, so the reported error is
/// the leftmost token that cannot continue the expression). Whitespace between tokens is free; <c>$A.f</c>, <c>$A["f"]</c> and <c>[field]</c>
/// are single tokens.
/// </summary>
internal sealed class ExprLexer(string source)
{
    private static readonly string[] TwoCharOps = ["==", "!=", "<=", ">=", "&&", "||"];
    private const string OneCharOps = "<>!+-*/%^(),";
    private int _pos;

    public static bool IsKeyword(string s) => s is "and" or "or" or "not" or "true" or "false" or "null";

    private static bool IsIdentStart(char c) => char.IsAsciiLetter(c) || c == '_';

    private static bool IsIdentPart(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';

    public static ExprSyntaxException Syntax(string message, int at, int length = 1) => new(new ExprError(ExprCodes.Syntax, message, at, length));

    public ExprToken Next()
    {
        while (_pos < source.Length && char.IsWhiteSpace(source[_pos])) _pos++;
        var start = _pos;
        if (_pos >= source.Length) return new ExprToken(ExprTokenKind.End, start, 0, "");
        var c = source[_pos];
        if (char.IsAsciiDigit(c)) return Number(start);
        if (IsIdentStart(c))
        {
            var name = Ident();
            return new ExprToken(IsKeyword(name) ? ExprTokenKind.Keyword : ExprTokenKind.Ident, start, _pos - start, name);
        }
        switch (c)
        {
            case '$': return Ref(start);
            case '"' or '\'':
            {
                var value = String();
                return new ExprToken(ExprTokenKind.String, start, _pos - start, source[start.._pos], value);
            }
            case '[':
            {
                var close = source.IndexOf(']', start + 1);
                if (close < 0) throw Syntax("Unterminated field name: '[' without ']'.", start);
                if (close == start + 1) throw Syntax("Empty field name.", start, 2);
                _pos = close + 1;
                return new ExprToken(ExprTokenKind.Field, start, _pos - start, source[start.._pos], source[(start + 1)..close]);
            }
        }
        foreach (var op in TwoCharOps)
            if (string.CompareOrdinal(source, start, op, 0, 2) == 0)
            {
                _pos += 2;
                return new ExprToken(ExprTokenKind.Op, start, 2, op);
            }
        if (OneCharOps.Contains(c, StringComparison.Ordinal))
        {
            _pos++;
            return new ExprToken(ExprTokenKind.Op, start, 1, c.ToString());
        }
        throw Syntax($"Unexpected character '{c}'.", start);
    }

    private string Ident()
    {
        var start = _pos;
        while (_pos < source.Length && IsIdentPart(source[_pos])) _pos++;
        return source[start.._pos];
    }

    private bool At(int i, Func<char, bool> test) => i < source.Length && test(source[i]);

    private ExprToken Number(int start)
    {
        while (At(_pos, char.IsAsciiDigit)) _pos++;
        if (At(_pos, c => c == '.') && At(_pos + 1, char.IsAsciiDigit))
        {
            _pos++;
            while (At(_pos, char.IsAsciiDigit)) _pos++;
        }
        if (At(_pos, c => c is 'e' or 'E'))
        {
            var digits = At(_pos + 1, c => c is '+' or '-') ? _pos + 2 : _pos + 1;
            if (At(digits, char.IsAsciiDigit))
            {
                _pos = digits;
                while (At(_pos, char.IsAsciiDigit)) _pos++;
            }
        }
        var text = source[start.._pos];
        return new ExprToken(ExprTokenKind.Number, start, _pos - start, text, Number: double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture));
    }

    /// <summary>A quoted string at <c>_pos</c> (escapes \\ \" \' \n \t); unterminated: an error at its quote, a bad escape: at the backslash.</summary>
    private string String()
    {
        var start = _pos;
        var quote = source[_pos++];
        var sb = new StringBuilder();
        while (_pos < source.Length)
        {
            var c = source[_pos];
            if (c == quote)
            {
                _pos++;
                return sb.ToString();
            }
            if (c == '\\')
            {
                if (_pos + 1 >= source.Length) break;
                sb.Append(source[_pos + 1] switch
                {
                    '\\' => '\\',
                    '"' => '"',
                    '\'' => '\'',
                    'n' => '\n',
                    't' => '\t',
                    _ => throw Syntax($"Unknown escape '\\{source[_pos + 1]}'.", _pos, 2),
                });
                _pos += 2;
                continue;
            }
            sb.Append(c);
            _pos++;
        }
        throw Syntax("Unterminated string.", start, source.Length - start);
    }

    /// <summary><c>$IDENT</c>, optionally followed (without whitespace) by <c>.IDENT</c> or <c>["field"]</c>.</summary>
    private ExprToken Ref(int start)
    {
        _pos++;
        if (!At(_pos, IsIdentStart)) throw Syntax("Expected a query ref after '$' (e.g. $A).", start);
        var name = Ident();
        string? field = null;
        if (At(_pos, c => c == '.'))
        {
            if (!At(_pos + 1, IsIdentStart)) throw Syntax("Expected a field name after '.'.", _pos);
            _pos++;
            field = Ident();
        }
        else if (At(_pos, c => c == '['))
        {
            var open = _pos++;
            if (!At(_pos, c => c is '"' or '\'')) throw Syntax("Expected a quoted field name after '['.", open);
            field = String();
            if (!At(_pos, c => c == ']')) throw Syntax("Expected ']'.", _pos);
            _pos++;
        }
        return new ExprToken(ExprTokenKind.Ref, start, _pos - start, name, field);
    }
}
