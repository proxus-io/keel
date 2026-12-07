using System.Buffers;
using System.Text.Json;
using Keel.Criteria;
using Keel.Query;
using Keel.Runtime.Json;
using Keel.Views;

namespace Keel.Runtime.ObjectSets;

/// <summary>A create / update body of <c>/api/object-sets</c>, shape-checked (the model and permission checks follow in the endpoint).</summary>
public sealed record ObjectSetInput(string? Name, string? Caption, IReadOnlyDictionary<string, string> Captions, string? Entity,
    ObjectSetKind? Scope, CriteriaNode? Criteria, IReadOnlyList<ObjectSetStep> Traverse, IReadOnlyList<SortSpec> Sort);

/// <summary>
/// Handwritten (reflection-free), strict JSON of object sets. Request body: <c>{"name","caption","captions"?:{"tr":".."},"entity",
/// "scope":"user"|"tenant","criteria"?:{..}|null,"traverse"?:[{"relation":"documentedBy","direction"?:"out"|"in"}],
/// "sort"?:[{"field":"Name","desc"?:false}]}</c>. The stored <c>definition</c> column holds the last four (<see cref="DefinitionJson"/>).
/// Unknown or duplicate properties, wrong types and limit violations are 400 with a JSONPath-like location; criteria use
/// <see cref="CriteriaJson"/> with its limits.
/// </summary>
public static class ObjectSetJson
{
    /// <summary>A request body (create / update).</summary>
    public static ObjectSetInput ParseRequest(ReadOnlySpan<byte> utf8Json) => Parse(utf8Json, request: true);

    /// <summary>A stored definition (only <c>criteria</c>, <c>traverse</c>, <c>sort</c>, <c>captions</c>).</summary>
    public static ObjectSetInput ParseDefinition(string json) => Parse(System.Text.Encoding.UTF8.GetBytes(json), request: false);

    private static ObjectSetInput Parse(ReadOnlySpan<byte> utf8Json, bool request)
    {
        if (utf8Json.Length > ObjectSetRules.MaxDefinitionBytes + 4096)
            throw new CriteriaFormatException($"The object set exceeds {ObjectSetRules.MaxDefinitionBytes} bytes.", "$");
        var reader = new Utf8JsonReader(utf8Json, JsonLimits.ReaderOptions);
        JsonReading.Start(ref reader);
        JsonReading.Expect(ref reader, JsonTokenType.StartObject, "$", "an object");
        string? name = null, caption = null, entity = null;
        ObjectSetKind? scope = null;
        CriteriaNode? criteria = null;
        var captions = new Dictionary<string, string>(StringComparer.Ordinal);
        var traverse = new List<ObjectSetStep>();
        var sort = new List<SortSpec>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            JsonReading.Next(ref reader, "$");
            if (reader.TokenType == JsonTokenType.EndObject) break;
            var property = JsonReading.ReadPropertyName(ref reader, "$");
            var path = "$." + property;
            if (!seen.Add(property)) throw new CriteriaFormatException("Duplicate property.", path);
            JsonReading.Next(ref reader, path);
            switch (property)
            {
                case "name" when request: name = JsonReading.ReadString(ref reader, path); break;
                case "caption" when request: caption = JsonReading.ReadString(ref reader, path); break;
                case "entity" when request: entity = JsonReading.ReadString(ref reader, path); break;
                case "scope" when request:
                    scope = JsonReading.ReadString(ref reader, path) switch
                    {
                        "user" => ObjectSetKind.User,
                        "tenant" => ObjectSetKind.Tenant,
                        _ => throw new CriteriaFormatException("'scope' must be \"user\" or \"tenant\".", path),
                    };
                    break;
                case "captions": ReadCaptions(ref reader, path, captions); break;
                case "criteria":
                    if (reader.TokenType != JsonTokenType.Null) criteria = CriteriaJson.Read(ref reader, path);
                    break;
                case "traverse": ReadTraverse(ref reader, path, traverse); break;
                case "sort": ReadSort(ref reader, path, sort); break;
                default: throw new CriteriaFormatException("Unknown property.", path);
            }
        }
        JsonReading.End(ref reader);
        return new ObjectSetInput(name, caption, captions, entity, scope, criteria, traverse, sort);
    }

    private static void ReadCaptions(ref Utf8JsonReader reader, string path, Dictionary<string, string> captions)
    {
        JsonReading.Expect(ref reader, JsonTokenType.StartObject, path, "an object");
        while (true)
        {
            JsonReading.Next(ref reader, path);
            if (reader.TokenType == JsonTokenType.EndObject) return;
            var locale = JsonReading.ReadPropertyName(ref reader, path);
            var item = path + "." + locale;
            if (locale.Length is 0 or > 16 || !locale.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
                throw new CriteriaFormatException("A caption locale is 1 to 16 letters, digits or '-'.", item);
            JsonReading.Next(ref reader, item);
            var text = JsonReading.ReadString(ref reader, item);
            if (ObjectSetRules.CaptionError(text) is { } error) throw new CriteriaFormatException(error, item);
            if (!captions.TryAdd(locale, text)) throw new CriteriaFormatException("Duplicate property.", item);
            if (captions.Count > ObjectSetRules.MaxCaptions) throw new CriteriaFormatException($"At most {ObjectSetRules.MaxCaptions} captions.", path);
        }
    }

    private static void ReadTraverse(ref Utf8JsonReader reader, string path, List<ObjectSetStep> steps)
    {
        JsonReading.Expect(ref reader, JsonTokenType.StartArray, path, "an array");
        while (true)
        {
            JsonReading.Next(ref reader, path);
            if (reader.TokenType == JsonTokenType.EndArray) return;
            var item = $"{path}[{steps.Count}]";
            if (steps.Count >= ObjectSetRules.MaxSteps) throw new CriteriaFormatException($"At most {ObjectSetRules.MaxSteps} traversal steps.", path);
            JsonReading.Expect(ref reader, JsonTokenType.StartObject, item, "an object");
            string? relation = null;
            var direction = ObjectSetDirection.Any;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (true)
            {
                JsonReading.Next(ref reader, item);
                if (reader.TokenType == JsonTokenType.EndObject) break;
                var name = JsonReading.ReadPropertyName(ref reader, item);
                if (!seen.Add(name)) throw new CriteriaFormatException("Duplicate property.", item + "." + name);
                JsonReading.Next(ref reader, item + "." + name);
                if (name == "relation") relation = JsonReading.ReadString(ref reader, item + ".relation");
                else if (name == "direction")
                    direction = JsonReading.ReadString(ref reader, item + ".direction") switch
                    {
                        "out" => ObjectSetDirection.Out,
                        "in" => ObjectSetDirection.In,
                        _ => throw new CriteriaFormatException("'direction' must be \"out\" or \"in\".", item + ".direction"),
                    };
                else throw new CriteriaFormatException("Unknown property.", item + "." + name);
            }
            if (relation is not { Length: > 0 and <= 128 }) throw new CriteriaFormatException("Missing 'relation'.", item);
            steps.Add(new ObjectSetStep(relation, direction));
        }
    }

    private static void ReadSort(ref Utf8JsonReader reader, string path, List<SortSpec> sort)
    {
        JsonReading.Expect(ref reader, JsonTokenType.StartArray, path, "an array");
        while (true)
        {
            JsonReading.Next(ref reader, path);
            if (reader.TokenType == JsonTokenType.EndArray) return;
            var item = $"{path}[{sort.Count}]";
            if (sort.Count >= ObjectSetRules.MaxSort) throw new CriteriaFormatException($"At most {ObjectSetRules.MaxSort} sort fields.", path);
            JsonReading.Expect(ref reader, JsonTokenType.StartObject, item, "an object");
            string? field = null;
            var desc = false;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (true)
            {
                JsonReading.Next(ref reader, item);
                if (reader.TokenType == JsonTokenType.EndObject) break;
                var name = JsonReading.ReadPropertyName(ref reader, item);
                if (!seen.Add(name)) throw new CriteriaFormatException("Duplicate property.", item + "." + name);
                JsonReading.Next(ref reader, item + "." + name);
                if (name == "field") field = JsonReading.ReadString(ref reader, item + ".field");
                else if (name == "desc")
                    desc = reader.TokenType switch
                    {
                        JsonTokenType.True => true,
                        JsonTokenType.False => false,
                        _ => throw new CriteriaFormatException("Expected a boolean.", item + ".desc"),
                    };
                else throw new CriteriaFormatException("Unknown property.", item + "." + name);
            }
            if (field is not { Length: > 0 }) throw new CriteriaFormatException("Missing 'field'.", item);
            sort.Add(new SortSpec(field, desc));
        }
    }

    /// <summary>The stored <c>definition</c> JSON: <c>{"criteria","traverse","sort","captions"}</c> (deterministic).</summary>
    public static string DefinitionJson(CriteriaNode? criteria, IReadOnlyList<ObjectSetStep> traverse, IReadOnlyList<SortSpec> sort,
        IReadOnlyDictionary<string, string> captions)
    {
        var buffer = new ArrayBufferWriter<byte>(512);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            WriteBody(w, criteria, traverse, sort);
            w.WriteStartObject("captions");
            foreach (var (locale, text) in captions.OrderBy(c => c.Key, StringComparer.Ordinal)) w.WriteString(locale, text);
            w.WriteEndObject();
            w.WriteEndObject();
        }
        if (buffer.WrittenCount > ObjectSetRules.MaxDefinitionBytes)
            throw new KeelQueryException($"The object set exceeds {ObjectSetRules.MaxDefinitionBytes} bytes.");
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>Writes <c>"criteria"</c>, <c>"traverse"</c> and <c>"sort"</c> of a definition (API responses and storage).</summary>
    public static void WriteBody(Utf8JsonWriter w, CriteriaNode? criteria, IReadOnlyList<ObjectSetStep> traverse, IReadOnlyList<SortSpec> sort)
    {
        w.WritePropertyName("criteria");
        if (criteria is null) w.WriteNullValue(); else CriteriaJson.Write(w, criteria);
        w.WriteStartArray("traverse");
        foreach (var step in traverse)
        {
            w.WriteStartObject();
            w.WriteString("relation", step.Relation);
            if (step.Direction != ObjectSetDirection.Any) w.WriteString("direction", step.Direction == ObjectSetDirection.Out ? "out" : "in");
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteStartArray("sort");
        foreach (var s in sort)
        {
            w.WriteStartObject();
            w.WriteString("field", s.Field);
            if (s.Descending) w.WriteBoolean("desc", true);
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }
}
