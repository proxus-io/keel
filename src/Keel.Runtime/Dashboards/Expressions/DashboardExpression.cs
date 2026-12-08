namespace Keel.Runtime.Dashboards.Expressions;

/// <summary>
/// Dashboard expressions (the grammar of keel-react <c>dashboards/expr/index.ts</c>): expression queries (<c>$A / $B * 100</c>) and the row
/// expressions of transformations (<c>Price * Quantity</c>). The server only parses and checks them (no evaluation: they run in the browser);
/// both sides run the shared vectors of <c>web/packages/keel-react/tests/fixtures/dashboard-expressions.json</c>.
/// </summary>
public static class DashboardExpression
{
    /// <summary>Characters of an expression (longer: <see cref="ExprCodes.TooLong"/> at this offset).</summary>
    public const int MaxLength = 1024;

    /// <summary>Nesting of groups, call arguments, unary operators and exponents (deeper: <see cref="ExprCodes.TooDeep"/>).</summary>
    public const int MaxDepth = 64;

    /// <summary>The function catalog (names are lowercase and case-sensitive).</summary>
    public static readonly IReadOnlyList<ExprFunction> Functions =
    [
        new("abs", "x", 1, 1, "math"),
        new("round", "x, digits?", 1, 2, "math"),
        new("floor", "x", 1, 1, "math"),
        new("ceil", "x", 1, 1, "math"),
        new("sqrt", "x", 1, 1, "math"),
        new("pow", "x, y", 2, 2, "math"),
        new("log", "x", 1, 1, "math"),
        new("log10", "x", 1, 1, "math"),
        new("exp", "x", 1, 1, "math"),
        new("clamp", "x, lo, hi", 3, 3, "math"),
        new("if", "cond, a, b", 3, 3, "logic"),
        new("coalesce", "a, b, ...", 2, null, "logic"),
        new("isnull", "x", 1, 1, "logic"),
        new("avg", "x", 1, 1, "reduce"),
        new("sum", "x", 1, 1, "reduce"),
        new("count", "x", 1, 1, "reduce"),
        new("first", "x", 1, 1, "reduce"),
        new("last", "x", 1, 1, "reduce"),
        new("median", "x", 1, 1, "reduce"),
        new("min", "x, ...", 1, null, "reduce"),
        new("max", "x, ...", 1, null, "reduce"),
        new("delta", "x", 1, 1, "series"),
        new("rate", "x", 1, 1, "series"),
        new("cumsum", "x", 1, 1, "series"),
        new("movingavg", "x, n", 2, 2, "series"),
    ];

    /// <summary>The catalog entry of <paramref name="name"/> (exact, lowercase), or null.</summary>
    public static ExprFunction? Function(string name)
    {
        foreach (var f in Functions)
            if (string.Equals(f.Name, name, StringComparison.Ordinal)) return f;
        return null;
    }

    /// <summary>Parses <paramref name="source"/>: the syntax tree and what it uses, or the first error (syntax, tooLong, tooDeep).</summary>
    public static ExprParseResult Parse(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return ExprParser.Parse(source);
    }

    /// <summary>Parses and checks <paramref name="source"/> in <paramref name="context"/>: null when valid, else the first error.</summary>
    public static ExprError? Check(string source, ExprContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var parsed = Parse(source);
        return parsed.Error ?? ExprChecker.Check(parsed.Ast!, context);
    }
}

/// <summary>Error codes of dashboard expressions (the same as <c>ExprErrorCode</c> of the browser).</summary>
public static class ExprCodes
{
    public const string Syntax = "syntax";
    public const string UnknownFunction = "unknownFunction";
    public const string Arity = "arity";
    public const string UnknownRef = "unknownRef";
    public const string UnknownField = "unknownField";
    public const string RefInRow = "refInRow";
    public const string FieldInQuery = "fieldInQuery";
    public const string Cycle = "cycle";
    public const string TooLong = "tooLong";
    public const string TooDeep = "tooDeep";
}

/// <summary>An expression error: <see cref="ExprCodes"/> code, an English message, the 0-based character offset and length of the token.</summary>
public sealed record ExprError(string Code, string Message, int At, int Length = 0)
{
    /// <summary>The message with the code and offset, as reported by document validation: <c>Unexpected '.' (syntax at 8).</c></summary>
    public override string ToString() => $"{Message.TrimEnd('.')} ({Code} at {At}).";
}

/// <summary>A function of the catalog: argument signature for help, arity (<see cref="MaxArgs"/> null = unbounded) and group.</summary>
public sealed record ExprFunction(string Name, string Args, int MinArgs, int? MaxArgs, string Group);

/// <summary>What an expression uses: query refs (<c>$A</c> → <c>A</c>), bare fields and functions, distinct, in order of appearance.</summary>
public sealed record ExprInfo(IReadOnlyList<string> Refs, IReadOnlyList<string> Fields, IReadOnlyList<string> Functions);

/// <summary>The result of <see cref="DashboardExpression.Parse"/>: <see cref="Ast"/> and <see cref="Info"/>, or <see cref="Error"/>.</summary>
public sealed record ExprParseResult(ExprNode? Ast, ExprInfo? Info, ExprError? Error);

/// <summary>Where an expression is checked: <see cref="QueryExprContext"/> or <see cref="RowExprContext"/>.</summary>
public abstract record ExprContext;

/// <summary>
/// An expression query: <see cref="Refs"/> are the refs of the widget's queries, <see cref="Self"/> the query's own ref and
/// <see cref="Dependencies"/> the refs used by the widget's other expression queries (to find cycles).
/// </summary>
public sealed record QueryExprContext(
    IReadOnlyCollection<string> Refs,
    string? Self = null,
    IReadOnlyDictionary<string, IReadOnlyList<string>>? Dependencies = null) : ExprContext;

/// <summary>A row expression of a transformation; <see cref="Fields"/> (when known) are the frame's fields.</summary>
public sealed record RowExprContext(IReadOnlyCollection<string>? Fields = null) : ExprContext;
