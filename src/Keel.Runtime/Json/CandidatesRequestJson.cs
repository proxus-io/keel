using System.Text;
using System.Text.Json;
using Keel.Criteria;
using Keel.Query;

namespace Keel.Runtime.Json;

/// <summary>A lookup candidates request: the holder's current (unsaved) parameter values and a rows query of the target entity.</summary>
public sealed record CandidatesRequest(IReadOnlyDictionary<string, Operand?> This, QueryRequest Query);

/// <summary>
/// Strict reader of <c>POST /api/data/{entity}/candidates/{member}</c> bodies:
/// <c>{"this":{"CountryId":"…","Year":2026,"Note":null},"query":{"filter":..,"sort":[..],"select":[..],"take":20,"after":".."}}</c>.
/// <c>this</c> values are scalars (null = the parameter is null); <c>query</c> is a <see cref="QueryRequestJson"/> rows query (grouping,
/// aggregates, time ranges and tree levels are rejected). Both properties are optional; unknown or duplicate properties are rejected.
/// </summary>
public static class CandidatesRequestJson
{
    /// <summary>At most this many <c>this</c> values (a data source has few parameters).</summary>
    public const int MaxParameters = 32;

    public static CandidatesRequest Parse(string json) => Parse(Encoding.UTF8.GetBytes(json));

    public static CandidatesRequest Parse(ReadOnlySpan<byte> utf8Json)
    {
        var reader = new Utf8JsonReader(utf8Json, JsonLimits.ReaderOptions);
        JsonReading.Start(ref reader);
        JsonReading.Expect(ref reader, JsonTokenType.StartObject, "$", "an object");
        var values = new Dictionary<string, Operand?>(StringComparer.Ordinal);
        QueryRequest? query = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            JsonReading.Next(ref reader, "$");
            if (reader.TokenType == JsonTokenType.EndObject) break;
            var name = JsonReading.ReadPropertyName(ref reader, "$");
            var path = "$." + name;
            if (!seen.Add(name)) throw new CriteriaFormatException($"Duplicate property '{name}'.", "$");
            JsonReading.Next(ref reader, path);
            switch (name)
            {
                case "this":
                    ReadValues(ref reader, path, values);
                    break;
                case "query":
                    query = QueryRequestJson.Read(ref reader);
                    break;
                default:
                    throw new CriteriaFormatException($"Unknown property '{(name.Length > 64 ? name[..64] : name)}'.", "$");
            }
        }
        JsonReading.End(ref reader);
        query ??= new QueryRequest();
        if (query.GroupBy is not null || query.Aggregates.Count > 0 || query.From is not null || query.To is not null || query.Tree is not null)
            throw new CriteriaFormatException("Candidates support filter, sort, select, take and after only.", "$.query");
        return new CandidatesRequest(values, query);
    }

    private static void ReadValues(ref Utf8JsonReader reader, string path, Dictionary<string, Operand?> values)
    {
        JsonReading.Expect(ref reader, JsonTokenType.StartObject, path, "an object");
        while (true)
        {
            JsonReading.Next(ref reader, path);
            if (reader.TokenType == JsonTokenType.EndObject) return;
            var name = JsonReading.ReadPropertyName(ref reader, path);
            var item = path + "." + name;
            if (values.ContainsKey(name)) throw new CriteriaFormatException($"Duplicate property '{name}'.", path);
            if (values.Count == MaxParameters) throw new CriteriaFormatException($"More than {MaxParameters} values.", path);
            JsonReading.Next(ref reader, item);
            values[name] = reader.TokenType switch
            {
                JsonTokenType.Null => null,
                JsonTokenType.String => Operand.Of(JsonReading.ReadString(ref reader, item)),
                JsonTokenType.Number => new Operand(OperandKind.Number, JsonReading.ReadNumberText(ref reader, item)),
                JsonTokenType.True => Operand.Of(true),
                JsonTokenType.False => Operand.Of(false),
                _ => throw new CriteriaFormatException("Expected a string, number, boolean or null.", item),
            };
        }
    }
}
