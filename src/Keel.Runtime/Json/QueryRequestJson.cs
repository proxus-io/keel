using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Keel.Query;
using Keel.Runtime.Query;

namespace Keel.Runtime.Json;

/// <summary>
/// Handwritten reader/writer for <see cref="QueryRequest"/> (camelCase):
/// <c>{"filter":{..},"sort":[{"field":"Name","desc":true}],"select":["Name"],"groupBy":"Status",
/// "aggregates":[{"field":"Price","fn":"sum"}],"take":100,"after":"cursor","from":"2026-01-01T00:00:00Z","to":"...","tree":{"parent":"id"|null}}</c>.
/// Unknown or duplicate properties are rejected; criteria and string limits of <see cref="JsonLimits"/> apply.
/// </summary>
public static class QueryRequestJson
{
    public static QueryRequest Parse(string json) => Parse(Encoding.UTF8.GetBytes(json));

    public static QueryRequest Parse(ReadOnlySpan<byte> utf8Json)
    {
        var reader = new Utf8JsonReader(utf8Json, JsonLimits.ReaderOptions);
        var request = Read(ref reader);
        JsonReading.End(ref reader);
        return request;
    }

    public static QueryRequest Read(ref Utf8JsonReader reader)
    {
        const string root = "$";
        JsonReading.Start(ref reader);
        JsonReading.Expect(ref reader, JsonTokenType.StartObject, root, "a query object");

        Keel.Criteria.CriteriaNode? filter = null;
        IReadOnlyList<SortSpec> sort = [];
        IReadOnlyList<string>? select = null;
        string? groupBy = null, after = null, timeZone = null;
        IReadOnlyList<AggregateSpec> aggregates = [];
        var take = 100;
        DateTimeOffset? from = null, to = null;
        TreeLevel? tree = null;
        string? zoneMode = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        while (true)
        {
            JsonReading.Next(ref reader, root);
            if (reader.TokenType == JsonTokenType.EndObject) break;
            var name = JsonReading.ReadPropertyName(ref reader, root);
            var path = "$." + name;
            if (!seen.Add(name))
                throw new CriteriaFormatException($"Duplicate property '{name}'.", root);
            JsonReading.Next(ref reader, path);
            var isNull = reader.TokenType == JsonTokenType.Null;
            switch (name)
            {
                case "filter":
                    filter = isNull ? null : CriteriaJson.Read(ref reader, path);
                    break;
                case "sort":
                    sort = isNull ? [] : ReadArray(ref reader, path, JsonLimits.MaxSortSpecs, ReadSort);
                    break;
                case "select":
                    select = isNull ? null : ReadArray(ref reader, path, JsonLimits.MaxSelect, JsonReading.ReadString);
                    break;
                case "groupBy":
                    groupBy = isNull ? null : JsonReading.ReadString(ref reader, path);
                    break;
                case "aggregates":
                    aggregates = isNull ? [] : ReadArray(ref reader, path, JsonLimits.MaxAggregates, ReadAggregate);
                    break;
                case "take":
                    if (reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out take))
                        throw new CriteriaFormatException("Expected an integer.", path);
                    break;
                case "after":
                    after = isNull ? null : JsonReading.ReadString(ref reader, path);
                    break;
                case "from":
                    from = isNull ? null : ReadDateTime(ref reader, path);
                    break;
                case "to":
                    to = isNull ? null : ReadDateTime(ref reader, path);
                    break;
                case "tree":
                    tree = isNull ? null : ReadTree(ref reader, path);
                    break;
                case "timeZone":
                    timeZone = isNull ? null : JsonReading.ReadString(ref reader, path);
                    if (timeZone is { Length: 0 or > Time.KeelTimeZones.MaxIdLength })
                        throw new CriteriaFormatException($"'timeZone' must be a time zone id of 1 to {Time.KeelTimeZones.MaxIdLength} characters.", path);
                    break;
                case "zoneMode":
                    zoneMode = isNull ? null : JsonReading.ReadString(ref reader, path);
                    if (zoneMode is not (null or "business" or "viewer" or "tenant" or "utc"))
                        throw new CriteriaFormatException("'zoneMode' must be business, viewer, tenant or utc.", path);
                    break;
                default:
                    throw new CriteriaFormatException($"Unknown property '{(name.Length > 64 ? name[..64] : name)}'.", root);
            }
        }

        return new QueryRequest
        {
            Filter = filter, Sort = sort, Select = select, GroupBy = groupBy, Aggregates = aggregates,
            Take = take, After = after, From = from, To = to, Tree = tree, TimeZone = timeZone, ZoneMode = zoneMode,
        };
    }

    private delegate T ItemReader<T>(ref Utf8JsonReader reader, string path);

    private static List<T> ReadArray<T>(ref Utf8JsonReader reader, string path, int max, ItemReader<T> item)
    {
        JsonReading.Expect(ref reader, JsonTokenType.StartArray, path, "an array");
        var list = new List<T>();
        while (true)
        {
            JsonReading.Next(ref reader, path);
            if (reader.TokenType == JsonTokenType.EndArray) return list;
            if (list.Count == max)
                throw new CriteriaFormatException($"Array exceeds {max} items.", path);
            list.Add(item(ref reader, $"{path}[{list.Count}]"));
        }
    }

    private static SortSpec ReadSort(ref Utf8JsonReader reader, string path)
    {
        string? field = null;
        var desc = false;
        ReadSmallObject(ref reader, path, (ref Utf8JsonReader r, string name, string p) =>
        {
            switch (name)
            {
                case "field": field = JsonReading.ReadString(ref r, p); break;
                case "desc":
                    desc = r.TokenType switch
                    {
                        JsonTokenType.True => true,
                        JsonTokenType.False => false,
                        _ => throw new CriteriaFormatException("Expected true or false.", p),
                    };
                    break;
                default: throw new CriteriaFormatException($"Unknown property '{name}'.", path);
            }
        });
        return new SortSpec(field ?? throw new CriteriaFormatException("Missing 'field'.", path), desc);
    }

    private static AggregateSpec ReadAggregate(ref Utf8JsonReader reader, string path)
    {
        string? field = null;
        AggregateFunction? fn = null;
        ReadSmallObject(ref reader, path, (ref Utf8JsonReader r, string name, string p) =>
        {
            switch (name)
            {
                case "field": field = JsonReading.ReadString(ref r, p); break;
                case "fn":
                    fn = JsonReading.ReadString(ref r, p) switch
                    {
                        "count" => AggregateFunction.Count,
                        "sum" => AggregateFunction.Sum,
                        "min" => AggregateFunction.Min,
                        "max" => AggregateFunction.Max,
                        "avg" => AggregateFunction.Avg,
                        _ => throw new CriteriaFormatException("Unknown aggregate function.", p),
                    };
                    break;
                default: throw new CriteriaFormatException($"Unknown property '{name}'.", path);
            }
        });
        return new AggregateSpec(
            field ?? throw new CriteriaFormatException("Missing 'field'.", path),
            fn ?? throw new CriteriaFormatException("Missing 'fn'.", path));
    }

    /// <summary><c>{"parent":"id"|null}</c> (null or absent: the visible roots).</summary>
    private static TreeLevel ReadTree(ref Utf8JsonReader reader, string path)
    {
        Guid? parent = null;
        ReadSmallObject(ref reader, path, (ref Utf8JsonReader r, string name, string p) =>
        {
            if (name != "parent") throw new CriteriaFormatException($"Unknown property '{(name.Length > 64 ? name[..64] : name)}'.", path);
            if (r.TokenType == JsonTokenType.Null) return;
            parent = Guid.TryParse(JsonReading.ReadString(ref r, p), out var g) ? g : throw new CriteriaFormatException("Expected an object id.", p);
        });
        return new TreeLevel(parent);
    }

    private delegate void PropertyHandler(ref Utf8JsonReader reader, string name, string path);

    private static void ReadSmallObject(ref Utf8JsonReader reader, string path, PropertyHandler handler)
    {
        JsonReading.Expect(ref reader, JsonTokenType.StartObject, path, "an object");
        var seen = 0;
        string? previous = null;
        while (true)
        {
            JsonReading.Next(ref reader, path);
            if (reader.TokenType == JsonTokenType.EndObject) return;
            var name = JsonReading.ReadPropertyName(ref reader, path);
            if (++seen > 2 || name == previous)
                throw new CriteriaFormatException(name == previous ? $"Duplicate property '{name}'." : "Too many properties.", path);
            previous = name;
            JsonReading.Next(ref reader, path + "." + name);
            handler(ref reader, name, path + "." + name);
        }
    }

    private static DateTimeOffset ReadDateTime(ref Utf8JsonReader reader, string path)
    {
        var text = JsonReading.ReadString(ref reader, path);
        return OperandConverter.TryParseDateTime(text, out var value)
            ? value
            : throw new CriteriaFormatException("Expected an ISO-8601 date-time.", path);
    }

    // ----------------------------------------------------------------- writing

    public static string ToJson(QueryRequest request)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
            Write(writer, request);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    public static void Write(Utf8JsonWriter writer, QueryRequest request)
    {
        writer.WriteStartObject();
        if (request.Filter is not null)
        {
            writer.WritePropertyName("filter");
            CriteriaJson.Write(writer, request.Filter);
        }
        if (request.Sort.Count > 0)
        {
            writer.WriteStartArray("sort");
            foreach (var s in request.Sort)
            {
                writer.WriteStartObject();
                writer.WriteString("field", s.Field);
                if (s.Descending) writer.WriteBoolean("desc", true);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }
        if (request.Select is not null)
        {
            writer.WriteStartArray("select");
            foreach (var s in request.Select) writer.WriteStringValue(s);
            writer.WriteEndArray();
        }
        if (request.GroupBy is not null) writer.WriteString("groupBy", request.GroupBy);
        if (request.Aggregates.Count > 0)
        {
            writer.WriteStartArray("aggregates");
            foreach (var a in request.Aggregates)
            {
                writer.WriteStartObject();
                writer.WriteString("field", a.Field);
                writer.WriteString("fn", FieldResolver.AggregateName(a.Function));
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }
        writer.WriteNumber("take", request.Take);
        if (request.After is not null) writer.WriteString("after", request.After);
        if (request.From is { } from) writer.WriteString("from", Utc(from));
        if (request.To is { } to) writer.WriteString("to", Utc(to));
        if (request.Tree is { } tree)
        {
            writer.WriteStartObject("tree");
            if (tree.Parent is { } parent) writer.WriteString("parent", parent); else writer.WriteNull("parent");
            writer.WriteEndObject();
        }
        writer.WriteEndObject();
    }

    private static string Utc(DateTimeOffset value) =>
        value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);
}
