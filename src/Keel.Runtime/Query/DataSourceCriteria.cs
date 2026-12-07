using System.Collections.Concurrent;
using Keel.Criteria;
using Keel.Metadata;
using Keel.Runtime.Json;

namespace Keel.Runtime.Query;

/// <summary>
/// Data source criteria of reference members (<see cref="ReferenceAttribute{TTarget}.DataSourceCriteria"/>): parsing (cached per member),
/// <c>this.Member</c> parameter binding and the candidate filter. The bound criteria is a criteria of the <b>target</b> entity and is always
/// compiled in user mode (the caller's member read permissions of the target apply), so it never reveals more than the caller's own query
/// could. Binding rules:
/// <list type="bullet">
/// <item>A parameter is replaced by the holder's value as a literal (Guid/Date/DateTime/String as text, numbers and enums as numbers).</item>
/// <item>A null parameter makes its comparison FALSE (SQL: comparing with NULL is never TRUE), is dropped from <c>in</c> lists (an empty
/// list is FALSE) and makes <c>between</c> FALSE. Under <c>not</c> FALSE becomes TRUE: write <c>isNotNull</c> guards when that matters.</item>
/// </list>
/// </summary>
public static class DataSourceCriteria
{
    private static readonly ConcurrentDictionary<string, CriteriaNode> Parsed = new(StringComparer.Ordinal);

    /// <summary>The member name of a <c>this.Member</c> variable, or null when <paramref name="variable"/> is not a parameter.</summary>
    public static string? ParameterName(string variable)
    {
        if (!variable.StartsWith(CriteriaVariables.ThisPrefix, StringComparison.Ordinal)) return null;
        var name = variable[CriteriaVariables.ThisPrefix.Length..];
        if (name.Length is 0 or > 128 || !(char.IsAsciiLetter(name[0]) || name[0] == '_')) return null;
        foreach (var c in name)
            if (!char.IsAsciiLetterOrDigit(c) && c != '_') return null;
        return name;
    }

    /// <summary>The parsed data source criteria of <paramref name="member"/> (null when it has none). Validated at build time (KEEL043).</summary>
    public static CriteriaNode? Of(MemberDescriptor member) =>
        member.DataSourceCriteria is not { } json ? null : Parsed.GetOrAdd(member.Id, static (_, j) => CriteriaJson.ParseDataSource(j), json);

    /// <summary>Binds the parameters with the holder's row values (indexed by member index of <paramref name="holder"/>).</summary>
    public static CriteriaNode Bind(CriteriaNode node, EntityDescriptor holder, IReadOnlyList<TypedValue> row) =>
        Bind(node, name => holder.FindMember(name) is { } m ? ToOperand(row[m.Index]) : null);

    /// <summary>
    /// Binds the parameters with <paramref name="value"/> (null result = the parameter is null). Throws <see cref="KeelQueryException"/>
    /// for a variable that is neither well-known nor a parameter (cannot happen for build-time checked criteria).
    /// </summary>
    public static CriteriaNode Bind(CriteriaNode node, Func<string, Operand?> value)
    {
        switch (node)
        {
            case GroupNode g:
                return new GroupNode(g.Operator, [.. g.Operands.Select(o => Bind(o, value))]);
            case NotNode n:
                return new NotNode(Bind(n.Operand, value));
            case CompareNode c when Parameter(c.Value) is { } name:
                return value(name) is { } bound ? c with { Value = bound } : ConstantNode.False;
            case InNode i when i.Values.Any(v => Parameter(v) is not null):
            {
                var values = new List<Operand>(i.Values.Count);
                foreach (var v in i.Values)
                {
                    if (Parameter(v) is not { } name) values.Add(v);
                    else if (value(name) is { } literal) values.Add(literal);
                }
                return values.Count == 0 ? ConstantNode.False : i with { Values = values };
            }
            case BetweenNode b when Parameter(b.Low) is not null || Parameter(b.High) is not null:
            {
                Operand? low = Parameter(b.Low) is { } l ? value(l) : b.Low;
                Operand? high = Parameter(b.High) is { } h ? value(h) : b.High;
                return low is { } lo && high is { } hi ? b with { Low = lo, High = hi } : ConstantNode.False;
            }
            default:
                return node;
        }
    }

    /// <summary>Names of the <c>this.</c> parameters used by <paramref name="node"/> (distinct, in order of appearance).</summary>
    public static IReadOnlyList<string> Parameters(CriteriaNode node)
    {
        var names = new List<string>();
        void Add(Operand o)
        {
            if (Parameter(o) is { } name && !names.Contains(name)) names.Add(name);
        }
        void Walk(CriteriaNode n)
        {
            switch (n)
            {
                case GroupNode g: foreach (var o in g.Operands) Walk(o); break;
                case NotNode not: Walk(not.Operand); break;
                case CompareNode c: Add(c.Value); break;
                case InNode i: foreach (var v in i.Values) Add(v); break;
                case BetweenNode b: Add(b.Low); Add(b.High); break;
            }
        }
        Walk(node);
        return names;
    }

    /// <summary>A typed row value as a criteria literal (null for NULL; Json values are not parameters).</summary>
    public static Operand? ToOperand(TypedValue value)
    {
        if (value.IsNull) return null;
        return value.Type switch
        {
            DataType.Boolean => Operand.Of(value.AsBoolean),
            DataType.Int32 or DataType.Enum or DataType.Int64 or DataType.Decimal or DataType.Double => new Operand(OperandKind.Number, value.ToString()),
            DataType.Guid or DataType.String or DataType.Date or DataType.DateTime => Operand.Of(value.ToString()),
            _ => throw new KeelQueryException($"A {value.Type} value cannot be a data source parameter."),
        };
    }

    private static string? Parameter(Operand operand) =>
        operand.Kind == OperandKind.Variable && operand.Text is { } text ? ParameterName(text) : null;
}
