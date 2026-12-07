using System.Text.Json;
using Keel.Runtime;
using Keel.Runtime.Graph;

namespace Keel.AspNetCore.Http;

/// <summary>
/// Body of <c>POST /api/graph/neighbors|expand|path</c>, validated at the boundary (unknown properties, wrong types and out-of-range
/// numbers are 400): <c>{"entity","id","relations"?:[..≤32],"direction"?:"both|out|in","depth"?:1..4,"limit"?:1..50,"maxNodes"?:1..500,
/// "toEntity","toId","maxLength"?:1..6,"compact"?:bool}</c>.
/// </summary>
internal sealed record GraphRequest
{
    public const int MaxRelations = 32, MaxNameLength = 256;

    public string Entity { get; init; } = "";
    public Guid Id { get; init; }
    public HashSet<string>? Relations { get; init; }
    public GraphDirection Direction { get; init; }
    public int Depth { get; init; } = 2;
    public int Limit { get; init; } = GraphLimits.HardFanOut;
    public int MaxNodes { get; init; } = GraphLimits.HardMaxNodes;
    public string? ToEntity { get; init; }
    public Guid? ToId { get; init; }
    public int MaxLength { get; init; } = 4;
    /// <summary>Short property names (<c>e</c>, <c>r</c>) for LLM clients.</summary>
    public bool Compact { get; init; }

    public GraphFilter Filter => new(Relations, Direction);

    public GraphLimits Limits => new() { FanOut = Limit, MaxNodes = MaxNodes };

    public static GraphRequest Parse(ReadOnlySpan<byte> json)
    {
        if (json.IsEmpty) throw new KeelQueryException("Send a JSON body.");
        var reader = new Utf8JsonReader(json, new JsonReaderOptions { MaxDepth = 8 });
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) throw new KeelQueryException("The body must be a JSON object.");
        var r = new GraphRequest();
        string? entity = null;
        Guid? id = null;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var name = reader.GetString();
            reader.Read();
            switch (name)
            {
                case "entity": entity = Text(ref reader, name); break;
                case "id": id = ReadGuid(ref reader, name); break;
                case "toEntity": r = r with { ToEntity = Text(ref reader, name) }; break;
                case "toId": r = r with { ToId = ReadGuid(ref reader, name) }; break;
                case "relations": r = r with { Relations = Names(ref reader) }; break;
                case "direction":
                    r = r with
                    {
                        Direction = Text(ref reader, name) switch
                        {
                            "both" => GraphDirection.Both,
                            "out" => GraphDirection.Out,
                            "in" => GraphDirection.In,
                            _ => throw new KeelQueryException("'direction' must be \"both\", \"out\" or \"in\"."),
                        },
                    };
                    break;
                case "depth": r = r with { Depth = Int(ref reader, name, 1, GraphLimits.HardMaxDepth) }; break;
                case "limit": r = r with { Limit = Int(ref reader, name, 1, GraphLimits.HardFanOut) }; break;
                case "maxNodes": r = r with { MaxNodes = Int(ref reader, name, 1, GraphLimits.HardMaxNodes) }; break;
                case "maxLength": r = r with { MaxLength = Int(ref reader, name, 1, GraphLimits.HardMaxPathLength) }; break;
                case "compact":
                    if (reader.TokenType is not (JsonTokenType.True or JsonTokenType.False)) throw new KeelQueryException("'compact' must be a boolean.");
                    r = r with { Compact = reader.GetBoolean() };
                    break;
                default:
                    throw new KeelQueryException($"Unknown property '{(name is { Length: > 64 } ? name[..64] : name)}'.");
            }
        }
        if (entity is null || id is null) throw new KeelQueryException("'entity' and 'id' are required.");
        return r with { Entity = entity, Id = id.Value };
    }

    private static string Text(ref Utf8JsonReader reader, string? name)
    {
        if (reader.TokenType != JsonTokenType.String) throw new KeelQueryException($"'{name}' must be a string.");
        var s = reader.GetString()!;
        return s.Length is > 0 and <= MaxNameLength ? s : throw new KeelQueryException($"'{name}' must be 1..{MaxNameLength} characters.");
    }

    private static Guid ReadGuid(ref Utf8JsonReader reader, string? name) =>
        reader.TokenType == JsonTokenType.String && reader.TryGetGuid(out var g) ? g : throw new KeelQueryException($"'{name}' must be a GUID.");

    private static int Int(ref Utf8JsonReader reader, string? name, int min, int max) =>
        reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var v) && v >= min && v <= max
            ? v : throw new KeelQueryException($"'{name}' must be an integer {min}..{max}.");

    private static HashSet<string>? Names(ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.Null) return null;
        if (reader.TokenType != JsonTokenType.StartArray) throw new KeelQueryException("'relations' must be an array of names.");
        var names = new HashSet<string>(StringComparer.Ordinal);
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            names.Add(Text(ref reader, "relations"));
            if (names.Count > MaxRelations) throw new KeelQueryException($"At most {MaxRelations} relations.");
        }
        return names.Count == 0 ? throw new KeelQueryException("'relations' must not be empty (omit it for every relation).") : names;
    }
}
