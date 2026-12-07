using System.Buffers;
using System.Text;
using System.Text.Json;
using Keel.Criteria;
using Keel.Runtime.Json;

namespace Keel.Runtime.Dashboards;

/// <summary>
/// Dashboard criteria: the list API's criteria where a comparison may take its value from a variable,
/// <c>{"field":"Machine","op":"in","param":"machine"}</c> (ops: eq ne lt le gt ge contains startsWith endsWith in). Variables are substituted
/// by the query executor; for validation (<see cref="ForValidation"/>) each variable node becomes <c>{"field","op":"isNotNull"}</c>, so the
/// field is resolved with the caller's permissions, and the operator is checked separately against the field's type.
/// </summary>
public static class DashboardCriteria
{
    /// <summary>Operators of a variable node.</summary>
    public static readonly IReadOnlyDictionary<string, CompareOperator?> ParamOperators = new Dictionary<string, CompareOperator?>(StringComparer.Ordinal)
    {
        ["eq"] = CompareOperator.Eq, ["ne"] = CompareOperator.Ne, ["lt"] = CompareOperator.Lt, ["le"] = CompareOperator.Le,
        ["gt"] = CompareOperator.Gt, ["ge"] = CompareOperator.Ge, ["contains"] = CompareOperator.Contains,
        ["startsWith"] = CompareOperator.StartsWith, ["endsWith"] = CompareOperator.EndsWith, ["in"] = null,
    };

    /// <summary>A variable node of a criteria: field, operator (null = <c>in</c>) and variable name.</summary>
    public sealed record ParamNode(string Field, CompareOperator? Operator, string Param);

    /// <summary>The variable names referenced by <paramref name="criteria"/> (canonical JSON).</summary>
    public static IEnumerable<string> Params(string criteria) => ForValidation(criteria).Params.Select(p => p.Param).Distinct(StringComparer.Ordinal);

    /// <summary>
    /// The criteria with every variable node replaced by a null check of its field (parse it with <see cref="CriteriaJson.Parse(string)"/>), and
    /// the variable nodes. A malformed variable node is a <see cref="CriteriaFormatException"/>.
    /// </summary>
    public static (CriteriaNode Criteria, IReadOnlyList<ParamNode> Params) ForValidation(string criteria)
    {
        ArgumentNullException.ThrowIfNull(criteria);
        var nodes = new List<ParamNode>();
        var buffer = new ArrayBufferWriter<byte>(criteria.Length + 16);
        try
        {
            using var document = JsonDocument.Parse(criteria, new JsonDocumentOptions { MaxDepth = DashboardJson.ReaderOptions.MaxDepth });
            using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { MaxDepth = DashboardJson.ReaderOptions.MaxDepth }))
                Rewrite(w, document.RootElement, "$", nodes);
        }
        catch (JsonException ex)
        {
            throw new CriteriaFormatException("Malformed JSON.", "$", ex);
        }
        return (CriteriaJson.Parse(buffer.WrittenSpan), nodes);
    }

    private static void Rewrite(Utf8JsonWriter w, JsonElement e, string path, List<ParamNode> nodes)
    {
        if (e.ValueKind != JsonValueKind.Object)
        {
            e.WriteTo(w);
            return;
        }
        if (e.TryGetProperty("param", out var param))
        {
            string? field = null, op = null;
            foreach (var p in e.EnumerateObject())
            {
                switch (p.Name)
                {
                    case "field" when p.Value.ValueKind == JsonValueKind.String: field = p.Value.GetString(); break;
                    case "op" when p.Value.ValueKind == JsonValueKind.String: op = p.Value.GetString(); break;
                    case "param" when p.Value.ValueKind == JsonValueKind.String: break;
                    default: throw new CriteriaFormatException("A variable node is {\"field\",\"op\",\"param\"} with string values.", path);
                }
            }
            if (field is null || op is null || !ParamOperators.TryGetValue(op, out var compare))
                throw new CriteriaFormatException("A variable node needs 'field' and 'op' (eq, ne, lt, le, gt, ge, contains, startsWith, endsWith, in).", path);
            nodes.Add(new ParamNode(field, compare, param.GetString()!));
            w.WriteStartObject();
            w.WriteString("field", field);
            w.WriteString("op", "isNotNull");
            w.WriteEndObject();
            return;
        }
        w.WriteStartObject();
        foreach (var p in e.EnumerateObject())
        {
            w.WritePropertyName(p.Name);
            var child = path + "." + p.Name;
            switch (p.Name)
            {
                case "and" or "or" when p.Value.ValueKind == JsonValueKind.Array:
                    w.WriteStartArray();
                    var i = 0;
                    foreach (var item in p.Value.EnumerateArray()) Rewrite(w, item, $"{child}[{i++}]", nodes);
                    w.WriteEndArray();
                    break;
                case "not" or "where":
                    Rewrite(w, p.Value, child, nodes);
                    break;
                default:
                    p.Value.WriteTo(w);
                    break;
            }
        }
        w.WriteEndObject();
    }

    /// <summary>The canonical JSON of a parsed criteria (e.g. a code dashboard's), for a document.</summary>
    public static string ToJson(CriteriaNode node) => DashboardJson.Canonical(Encoding.UTF8.GetBytes(CriteriaJson.ToJson(node)), "$");
}
