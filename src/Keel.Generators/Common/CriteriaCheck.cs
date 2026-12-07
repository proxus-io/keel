using System.Globalization;
using System.Text;

namespace Keel.Generators.Common;

/// <summary>
/// Compile-time check of a criteria JSON string (the wire format of Keel.Runtime CriteriaJson): JSON syntax, node shapes,
/// operators, variables and field names. Field paths are resolved by <c>resolveField</c> (a member name, or one reference hop
/// "Category.Code"). The runtime parses the criteria again strictly at startup; this check only moves mistakes to build time.
/// </summary>
internal static class CriteriaCheck
{
    private static readonly HashSet<string> CompareOps = ["eq", "ne", "lt", "le", "gt", "ge", "contains", "startsWith", "endsWith"];
    private static readonly HashSet<string> Variables = ["currentUserId", "currentTenantId", "now", "today"];
    private static readonly HashSet<string> Periods = ["today", "yesterday", "tomorrow", "thisWeek", "lastWeek", "nextWeek", "thisMonth",
        "lastMonth", "thisQuarter", "lastQuarter", "thisYear", "lastYear", "lastNDays", "nextNDays", "thisShift", "lastShift",
        "productionDay", "lastProductionDay"];

    /// <summary>Null when valid, otherwise a short reason. <paramref name="resolveThis"/> (data source criteria only) accepts
    /// <c>{"var":"this.Member"}</c> operands whose member it accepts; without it such variables are unknown.</summary>
    public static string? Validate(string json, Func<string, bool> resolveField, Func<string, bool>? resolveThis = null)
    {
        object? root;
        try
        {
            var parser = new Parser(json);
            root = parser.ParseValue();
            parser.SkipWhitespace();
            if (!parser.AtEnd) return "unexpected text after the JSON value";
        }
        catch (FormatException ex)
        {
            return "malformed JSON: " + ex.Message;
        }
        return Node(root, "$", resolveField, resolveThis);
    }

    private static bool IsVariable(object? value, Func<string, bool>? resolveThis) => value is string v
        && (Variables.Contains(v) || (resolveThis is not null && v.StartsWith("this.", StringComparison.Ordinal) && resolveThis(v.Substring(5))));

    private static string? Node(object? value, string path, Func<string, bool> resolveField, Func<string, bool>? resolveThis)
    {
        if (value is not List<KeyValuePair<string, object?>> obj) return $"{path}: expected a criteria object";
        var props = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var p in obj)
        {
            if (props.ContainsKey(p.Key)) return $"{path}: duplicate property '{p.Key}'";
            props[p.Key] = p.Value;
        }
        if (props.TryGetValue("and", out var and) || props.TryGetValue("or", out and))
        {
            if (props.Count != 1) return $"{path}: a group node must have exactly one property";
            if (and is not List<object?> children) return $"{path}: expected an array";
            for (var i = 0; i < children.Count; i++)
                if (Node(children[i], $"{path}[{i}]", resolveField, resolveThis) is { } error) return error;
            return null;
        }
        if (props.TryGetValue("not", out var not))
            return props.Count != 1 ? $"{path}: a group node must have exactly one property" : Node(not, path + ".not", resolveField, resolveThis);
        if (props.TryGetValue("const", out var constant))
            return props.Count != 1 || constant is not bool ? $"{path}: 'const' must be the only property and a boolean" : null;

        if (props.ContainsKey("collection"))
            return $"{path}: collection criteria (any/all/count) are supported in queries and server code only, not in rules or action criteria";
        if (!props.TryGetValue("field", out var fieldValue) || fieldValue is not string field) return $"{path}: missing 'field'";
        if (!props.TryGetValue("op", out var opValue) || opValue is not string op) return $"{path}: missing 'op'";
        if (!resolveField(field)) return $"{path}: unknown field '{field}'";
        var operands = new HashSet<string>(props.Keys.Where(k => k is not ("field" or "op")), StringComparer.Ordinal);
        bool Only(params string[] names) => operands.SetEquals(names);
        if (CompareOps.Contains(op))
        {
            if (Only("value")) return props["value"] is List<KeyValuePair<string, object?>> or List<object?> ? $"{path}: 'value' must be a scalar" : null;
            if (Only("var")) return IsVariable(props["var"], resolveThis) ? null : $"{path}: unknown variable";
            return $"{path}: operator '{op}' requires 'value' or 'var'";
        }
        return op switch
        {
            "in" => Only("values") && props["values"] is List<object?> list && list.All(o => IsOperand(o, resolveThis)) ? null : $"{path}: 'in' requires a 'values' array",
            "between" => Only("low", "high") && IsOperand(props["low"], resolveThis) && IsOperand(props["high"], resolveThis) ? null : $"{path}: 'between' requires 'low' and 'high'",
            "isNull" or "isNotNull" => operands.Count == 0 ? null : $"{path}: '{op}' takes no operand",
            "inPeriod" => Period(props, path, Only("period"), Only("period", "days")),
            _ => $"{path}: unknown operator '{op}'",
        };
    }

    /// <summary><c>inPeriod</c>: a known period; <c>days</c> (1..3660) exactly for lastNDays / nextNDays.</summary>
    private static string? Period(Dictionary<string, object?> props, string path, bool periodOnly, bool withDays)
    {
        if (!periodOnly && !withDays) return $"{path}: 'inPeriod' requires 'period' (and 'days' for lastNDays / nextNDays)";
        if (props["period"] is not string period || !Periods.Contains(period)) return $"{path}: unknown period";
        var takesDays = period is "lastNDays" or "nextNDays";
        if (takesDays != withDays) return takesDays ? $"{path}: '{period}' requires 'days'" : $"{path}: '{period}' takes no 'days'";
        if (withDays && (props["days"] is not decimal d || d != decimal.Truncate(d) || d < 1 || d > 3660))
            return $"{path}: 'days' must be an integer from 1 to 3660";
        return null;
    }

    private static bool IsOperand(object? value, Func<string, bool>? resolveThis) => value switch
    {
        List<KeyValuePair<string, object?>> o => o.Count == 1 && o[0].Key == "var" && IsVariable(o[0].Value, resolveThis),
        List<object?> => false,
        _ => true,
    };

    /// <summary>Minimal JSON reader: objects → ordered key/value lists, arrays → lists, strings, numbers (decimal), booleans, null.</summary>
    internal sealed class Parser(string text)
    {
        private int _pos;

        public bool AtEnd => _pos >= text.Length;

        public void SkipWhitespace()
        {
            while (_pos < text.Length && text[_pos] is ' ' or '\t' or '\r' or '\n') _pos++;
        }

        public object? ParseValue()
        {
            SkipWhitespace();
            if (AtEnd) throw new FormatException("unexpected end");
            var c = text[_pos];
            switch (c)
            {
                case '{': return ParseObject();
                case '[': return ParseArray();
                case '"': return ParseString();
                case 't': Literal("true"); return true;
                case 'f': Literal("false"); return false;
                case 'n': Literal("null"); return null;
                default:
                    if (c == '-' || char.IsDigit(c)) return ParseNumber();
                    throw new FormatException($"unexpected '{c}' at {_pos}");
            }
        }

        private List<KeyValuePair<string, object?>> ParseObject()
        {
            _pos++;
            var result = new List<KeyValuePair<string, object?>>();
            SkipWhitespace();
            if (Peek('}')) { _pos++; return result; }
            while (true)
            {
                SkipWhitespace();
                if (!Peek('"')) throw new FormatException($"expected a property name at {_pos}");
                var name = ParseString();
                SkipWhitespace();
                Expect(':');
                result.Add(new KeyValuePair<string, object?>(name, ParseValue()));
                SkipWhitespace();
                if (Peek(',')) { _pos++; continue; }
                Expect('}');
                return result;
            }
        }

        private List<object?> ParseArray()
        {
            _pos++;
            var result = new List<object?>();
            SkipWhitespace();
            if (Peek(']')) { _pos++; return result; }
            while (true)
            {
                result.Add(ParseValue());
                SkipWhitespace();
                if (Peek(',')) { _pos++; continue; }
                Expect(']');
                return result;
            }
        }

        private string ParseString()
        {
            _pos++;
            var sb = new StringBuilder();
            while (true)
            {
                if (AtEnd) throw new FormatException("unterminated string");
                var c = text[_pos++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                if (AtEnd) throw new FormatException("unterminated escape");
                var e = text[_pos++];
                switch (e)
                {
                    case '"' or '\\' or '/': sb.Append(e); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (_pos + 4 > text.Length || !int.TryParse(text.Substring(_pos, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code))
                            throw new FormatException("invalid \\u escape");
                        sb.Append((char)code);
                        _pos += 4;
                        break;
                    default: throw new FormatException($"invalid escape '\\{e}'");
                }
            }
        }

        private object ParseNumber()
        {
            var start = _pos;
            while (_pos < text.Length && (char.IsDigit(text[_pos]) || text[_pos] is '-' or '+' or '.' or 'e' or 'E')) _pos++;
            var s = text.Substring(start, _pos - start);
            if (!decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && !double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                throw new FormatException($"invalid number '{s}'");
            return d;
        }

        private void Literal(string word)
        {
            if (string.CompareOrdinal(text, _pos, word, 0, word.Length) != 0) throw new FormatException($"unexpected token at {_pos}");
            _pos += word.Length;
        }

        private bool Peek(char c) => _pos < text.Length && text[_pos] == c;

        private void Expect(char c)
        {
            if (!Peek(c)) throw new FormatException($"expected '{c}' at {_pos}");
            _pos++;
        }
    }
}
