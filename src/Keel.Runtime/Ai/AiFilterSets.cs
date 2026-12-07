using System.Buffers;
using System.Text;
using System.Text.Json;
using Keel.Criteria;

namespace Keel.Runtime.Ai;

/// <summary>A named object set a natural-language filter may use (<c>{"inSet":name}</c>): visible to and evaluable by the caller.</summary>
public sealed record AiFilterSet(string Name, string Caption);

/// <summary>
/// The object sets offered to the model for one entity and caller (sets yielding objects of the entity that the caller may see and evaluate,
/// at most <see cref="MaxSets"/>). They are per user (personal sets), so they go into the volatile user turn, not the cached model context;
/// only names and captions leave the server. The answer's <c>sets</c> must name offered sets exactly.
/// </summary>
public static class AiFilterSets
{
    public const int MaxSets = 20;

    /// <summary>The <c>&lt;sets&gt;</c> block of the user turn (empty when none).</summary>
    public static string Block(IReadOnlyList<AiFilterSet> sets)
    {
        if (sets.Count == 0) return "";
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartArray();
            foreach (var s in sets.Take(MaxSets))
            {
                w.WriteStartObject();
                w.WriteString("name", s.Name);
                w.WriteString("caption", s.Caption.Replace("<", "", StringComparison.Ordinal).Replace(">", "", StringComparison.Ordinal));
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        return "<sets>\n" + Encoding.UTF8.GetString(buffer.WrittenSpan) + "\n</sets>\n";
    }

    /// <summary>The answer's <c>sets</c> as <see cref="InSetNode"/>s; a name that was not offered ⇒ 422 invalid.</summary>
    public static List<CriteriaNode> Read(JsonElement array, IReadOnlyList<AiFilterSet> offered, ref int count, int maxConditions)
    {
        var list = new List<CriteriaNode>();
        if (array.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return list;
        if (array.ValueKind != JsonValueKind.Array) throw KeelAiException.Invalid();
        foreach (var s in array.EnumerateArray())
        {
            if (++count > maxConditions) throw KeelAiException.TooComplex();
            if (s.ValueKind != JsonValueKind.String || offered.FirstOrDefault(o => s.ValueEquals(o.Name)) is not { } set)
                throw KeelAiException.Invalid();
            list.Add(new InSetNode(set.Name));
        }
        return list;
    }
}
