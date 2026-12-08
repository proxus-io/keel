namespace Keel.Runtime.Dashboards.Expressions;

/// <summary>
/// Recursive-descent parser of dashboard expressions:
/// <code>
/// or := and (('or' | '||') and)*        and := not (('and' | '&amp;&amp;') not)*        not := ('not' | '!') not | cmp
/// cmp := add (cmpop add)?               add := mul (('+' | '-') mul)*              mul := unary (('*' | '/' | '%') unary)*
/// unary := '-' unary | pow              pow := primary ('^' unary)?
/// primary := NUMBER | STRING | true | false | null | $ref | field | call | '(' or ')'
/// </code>
/// The first error stops the parse: tooLong (more than <see cref="DashboardExpression.MaxLength"/> characters, at that offset), tooDeep
/// (a group, call, unary operator or exponent opening level <see cref="DashboardExpression.MaxDepth"/> + 1, at its token) or syntax (at the
/// leftmost token that cannot continue the expression; the end of the input is at <c>source.Length</c>).
/// </summary>
internal sealed class ExprParser
{
    private static readonly string[] Comparisons = ["==", "!=", "<", "<=", ">", ">="];

    private readonly ExprLexer _lexer;
    private ExprToken _token;
    private int _depth;
    private readonly List<string> _refs = [], _fields = [], _functions = [];

    private ExprParser(string source) => _lexer = new ExprLexer(source);

    public static ExprParseResult Parse(string source)
    {
        if (source.Length > DashboardExpression.MaxLength)
            return new ExprParseResult(null, null, new ExprError(ExprCodes.TooLong,
                $"The expression exceeds {DashboardExpression.MaxLength} characters.", DashboardExpression.MaxLength, source.Length - DashboardExpression.MaxLength));
        var parser = new ExprParser(source);
        try
        {
            parser.Advance();
            var ast = parser.Or();
            if (parser._token.Kind != ExprTokenKind.End) throw parser.Unexpected();
            return new ExprParseResult(ast, new ExprInfo(parser._refs, parser._fields, parser._functions), null);
        }
        catch (ExprSyntaxException ex)
        {
            return new ExprParseResult(null, null, ex.Error);
        }
    }

    private void Advance() => _token = _lexer.Next();

    private ExprSyntaxException Unexpected() => _token.Kind == ExprTokenKind.End
        ? ExprLexer.Syntax("Unexpected end of the expression.", _token.At, 0)
        : ExprLexer.Syntax($"Unexpected '{Clip(_token.Kind is ExprTokenKind.Ref or ExprTokenKind.String or ExprTokenKind.Field ? Lexeme() : _token.Text)}'.",
            _token.At, _token.Length);

    private string Lexeme() => _token.Kind == ExprTokenKind.Ref ? "$" + _token.Text : _token.Text;

    private static string Clip(string s) => s.Length <= 32 ? s : s[..32] + "…";

    private void Enter(int at, int length)
    {
        if (++_depth > DashboardExpression.MaxDepth)
            throw new ExprSyntaxException(new ExprError(ExprCodes.TooDeep, $"The expression nests deeper than {DashboardExpression.MaxDepth} levels.", at, length));
    }

    private void Leave() => _depth--;

    private ExprNode Or()
    {
        var left = And();
        while (_token.IsKeyword("or") || _token.IsOp("||"))
        {
            var at = _token.At;
            Advance();
            left = new ExprBinary("or", left, And(), at);
        }
        return left;
    }

    private ExprNode And()
    {
        var left = Not();
        while (_token.IsKeyword("and") || _token.IsOp("&&"))
        {
            var at = _token.At;
            Advance();
            left = new ExprBinary("and", left, Not(), at);
        }
        return left;
    }

    private ExprNode Not()
    {
        if (!_token.IsKeyword("not") && !_token.IsOp("!")) return Comparison();
        var (at, length) = (_token.At, _token.Length);
        Enter(at, length);
        Advance();
        var arg = Not();
        Leave();
        return new ExprUnary("not", arg, at);
    }

    private ExprNode Comparison()
    {
        var left = Additive();
        if (_token.Kind != ExprTokenKind.Op || Array.IndexOf(Comparisons, _token.Text) < 0) return left;
        var (op, at) = (_token.Text, _token.At);
        Advance();
        return new ExprBinary(op, left, Additive(), at);
    }

    private ExprNode Additive()
    {
        var left = Multiplicative();
        while (_token.IsOp("+") || _token.IsOp("-"))
        {
            var (op, at) = (_token.Text, _token.At);
            Advance();
            left = new ExprBinary(op, left, Multiplicative(), at);
        }
        return left;
    }

    private ExprNode Multiplicative()
    {
        var left = Unary();
        while (_token.IsOp("*") || _token.IsOp("/") || _token.IsOp("%"))
        {
            var (op, at) = (_token.Text, _token.At);
            Advance();
            left = new ExprBinary(op, left, Unary(), at);
        }
        return left;
    }

    private ExprNode Unary()
    {
        if (!_token.IsOp("-")) return Power();
        var at = _token.At;
        Enter(at, 1);
        Advance();
        var arg = Unary();
        Leave();
        return new ExprUnary("-", arg, at);
    }

    private ExprNode Power()
    {
        var left = Primary();
        if (!_token.IsOp("^")) return left;
        var at = _token.At;
        Enter(at, 1);
        Advance();
        var right = Unary();
        Leave();
        return new ExprBinary("^", left, right, at);
    }

    private ExprNode Primary()
    {
        var t = _token;
        switch (t.Kind)
        {
            case ExprTokenKind.Number:
                Advance();
                return new ExprNumber(t.Number, t.At);
            case ExprTokenKind.String:
                Advance();
                return new ExprString(t.Value!, t.At);
            case ExprTokenKind.Keyword when t.Text is "true" or "false":
                Advance();
                return new ExprBool(t.Text == "true", t.At);
            case ExprTokenKind.Keyword when t.Text == "null":
                Advance();
                return new ExprNull(t.At);
            case ExprTokenKind.Ref:
                Advance();
                Add(_refs, t.Text);
                return new ExprRef(t.Text, t.Value, t.At, t.Length);
            case ExprTokenKind.Field:
                Advance();
                Add(_fields, t.Value!);
                return new ExprField(t.Value!, t.At, t.Length);
            case ExprTokenKind.Ident:
                Advance();
                if (!_token.IsOp("(")) // a bare field
                {
                    Add(_fields, t.Text);
                    return new ExprField(t.Text, t.At, t.Length);
                }
                return Call(t);
            case ExprTokenKind.Op when t.Text == "(":
            {
                Enter(t.At, 1);
                Advance();
                var inner = Or();
                if (!_token.IsOp(")")) throw Unexpected();
                Advance();
                Leave();
                return inner;
            }
            default:
                throw Unexpected();
        }
    }

    /// <summary>A call: <paramref name="name"/> was consumed, the current token is its '('.</summary>
    private ExprCall Call(ExprToken name)
    {
        Add(_functions, name.Text);
        Enter(_token.At, 1);
        Advance();
        var args = new List<ExprNode>();
        if (!_token.IsOp(")"))
        {
            while (true)
            {
                args.Add(Or());
                if (_token.IsOp(",")) Advance();
                else if (_token.IsOp(")")) break;
                else throw Unexpected();
            }
        }
        var end = _token.At + 1;
        Advance();
        Leave();
        return new ExprCall(name.Text, args, name.At, end - name.At);
    }

    private static void Add(List<string> list, string value)
    {
        if (!list.Contains(value, StringComparer.Ordinal)) list.Add(value);
    }
}
