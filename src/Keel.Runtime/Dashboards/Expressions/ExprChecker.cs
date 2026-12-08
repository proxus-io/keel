namespace Keel.Runtime.Dashboards.Expressions;

/// <summary>
/// Checks a parsed expression in its context, in source order (a call before its arguments), returning the first error:
/// <list type="bullet">
/// <item>calls: unknownFunction (names are lowercase, case-sensitive), arity;</item>
/// <item>query context: a bare field is fieldInQuery; <c>$X</c> is a cycle when X is the query itself or reaches it through
/// <see cref="QueryExprContext.Dependencies"/>, unknownRef when X is not a query of the widget;</item>
/// <item>row context: <c>$X</c> is refInRow; a field outside <see cref="RowExprContext.Fields"/> (when given) is unknownField.</item>
/// </list>
/// </summary>
internal static class ExprChecker
{
    public static ExprError? Check(ExprNode node, ExprContext context) => node switch
    {
        ExprRef r => Ref(r, context),
        ExprField f => Field(f, context),
        ExprCall c => Call(c, context),
        ExprUnary u => Check(u.Arg, context),
        ExprBinary b => Check(b.Left, context) ?? Check(b.Right, context),
        _ => null,
    };

    private static ExprError? Call(ExprCall c, ExprContext context)
    {
        if (DashboardExpression.Function(c.Name) is not { } f)
            return new ExprError(ExprCodes.UnknownFunction, $"Unknown function '{Clip(c.Name)}'.", c.At, c.Name.Length);
        if (c.Args.Count < f.MinArgs || (f.MaxArgs is { } max && c.Args.Count > max))
        {
            var expected = f.MaxArgs == f.MinArgs ? $"{f.MinArgs}" : f.MaxArgs is null ? $"at least {f.MinArgs}" : $"{f.MinArgs} to {f.MaxArgs}";
            return new ExprError(ExprCodes.Arity, $"{f.Name}({f.Args}) takes {expected} argument{(f.MaxArgs == 1 ? "" : "s")}, not {c.Args.Count}.", c.At, c.Length);
        }
        foreach (var arg in c.Args)
            if (Check(arg, context) is { } error) return error;
        return null;
    }

    private static ExprError? Ref(ExprRef r, ExprContext context)
    {
        if (context is not QueryExprContext q)
            return new ExprError(ExprCodes.RefInRow, $"Query references (${Clip(r.Ref)}) are not available in row expressions.", r.At, r.Length);
        if (q.Self is { } self && string.Equals(r.Ref, self, StringComparison.Ordinal))
            return new ExprError(ExprCodes.Cycle, $"Query {self} cannot reference itself.", r.At, r.Length);
        if (!q.Refs.Contains(r.Ref, StringComparer.Ordinal))
            return new ExprError(ExprCodes.UnknownRef, $"Unknown query '${Clip(r.Ref)}'.", r.At, r.Length);
        if (q.Self is { } target && q.Dependencies is { } dependencies && Reaches(r.Ref, target, dependencies))
            return new ExprError(ExprCodes.Cycle, $"${r.Ref} refers back to query {target}.", r.At, r.Length);
        return null;
    }

    /// <summary>Whether <paramref name="target"/> is reachable from <paramref name="start"/> through the dependencies.</summary>
    private static bool Reaches(string start, string target, IReadOnlyDictionary<string, IReadOnlyList<string>> dependencies)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { start };
        var stack = new Stack<string>();
        stack.Push(start);
        while (stack.Count > 0)
        {
            if (!dependencies.TryGetValue(stack.Pop(), out var next)) continue;
            foreach (var n in next)
            {
                if (string.Equals(n, target, StringComparison.Ordinal)) return true;
                if (seen.Add(n)) stack.Push(n);
            }
        }
        return false;
    }

    private static ExprError? Field(ExprField f, ExprContext context)
    {
        if (context is QueryExprContext)
            return new ExprError(ExprCodes.FieldInQuery, $"'{Clip(f.Name)}' is a field; query expressions use query refs ($A, $A.field).", f.At, f.Length);
        if (context is RowExprContext { Fields: { } fields } && !fields.Contains(f.Name, StringComparer.Ordinal))
            return new ExprError(ExprCodes.UnknownField, $"Unknown field '{Clip(f.Name)}'.", f.At, f.Length);
        return null;
    }

    private static string Clip(string s) => s.Length <= 64 ? s : s[..64] + "…";
}
