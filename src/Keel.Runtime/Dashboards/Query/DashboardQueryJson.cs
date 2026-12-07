using System.Text.Json;

namespace Keel.Runtime.Dashboards.Query;

/// <summary>
/// Strict reader of the <see cref="DashboardQueryRequest"/> envelope: unknown or duplicate properties, wrong types, too many queries,
/// variables or values are 400 for the whole request. The widget queries themselves are kept raw and parsed one by one
/// (<see cref="WidgetQueryJson.Parse"/>) so that one malformed query fails only itself.
/// </summary>
public static class DashboardQueryJson
{
    public static DashboardQueryRequest Parse(ReadOnlyMemory<byte> utf8)
    {
        if (utf8.IsEmpty) throw new KeelQueryException("Send a JSON body.");
        using var doc = JsonDocument.Parse(utf8, new JsonDocumentOptions { MaxDepth = DashboardQueryLimits.MaxDepth });
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new KeelQueryException("The body must be a JSON object.");
        DashboardTimeSpec? time = null;
        var variables = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        DashboardContextRef? context = null;
        List<DashboardQueryItem>? queries = null;
        foreach (var p in Properties(root, "$"))
        {
            switch (p.Name)
            {
                case "time": time = Time(p.Value, "time"); break;
                case "variables": Variables(p.Value, variables); break;
                case "context": context = p.Value.ValueKind == JsonValueKind.Null ? null : Context(p.Value); break;
                case "queries": queries = Queries(p.Value); break;
                default: throw Unknown(p.Name);
            }
        }
        if (time is null || queries is null) throw new KeelQueryException("'time' and 'queries' are required.");
        return new DashboardQueryRequest(time, variables, context, queries);
    }

    /// <summary>The properties of an object, rejecting duplicates.</summary>
    internal static IEnumerable<JsonProperty> Properties(JsonElement e, string path)
    {
        if (e.ValueKind != JsonValueKind.Object) throw new KeelQueryException($"'{path}' must be an object.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in e.EnumerateObject())
        {
            if (!seen.Add(p.Name)) throw new KeelQueryException("Duplicate property.");
            yield return p;
        }
    }

    internal static KeelQueryException Unknown(string name) => new($"Unknown property '{(name.Length > 64 ? name[..64] : name)}'.");

    internal static string String(JsonElement e, string name, int max = 256)
    {
        if (e.ValueKind != JsonValueKind.String || e.GetString() is not { Length: > 0 } s || s.Length > max)
            throw new KeelQueryException($"'{name}' must be a non-empty string (at most {max} characters).");
        return s;
    }

    internal static string? OptionalString(JsonElement e, string name, int max = 256) =>
        e.ValueKind == JsonValueKind.Null ? null : String(e, name, max);

    internal static int Int(JsonElement e, string name, int min, int max)
    {
        if (e.ValueKind != JsonValueKind.Number || !e.TryGetInt32(out var v) || v < min || v > max)
            throw new KeelQueryException($"'{name}' must be an integer {min}..{max}.");
        return v;
    }

    internal static bool Bool(JsonElement e, string name) => e.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => throw new KeelQueryException($"'{name}' must be true or false."),
    };

    /// <summary><c>{from, to?, zone?}</c>.</summary>
    public static DashboardTimeSpec Time(JsonElement e, string path)
    {
        string? from = null, to = null, zone = null;
        foreach (var p in Properties(e, path))
        {
            switch (p.Name)
            {
                case "from": from = String(p.Value, path + ".from", DashboardQueryLimits.MaxTokenLength); break;
                case "to": to = OptionalString(p.Value, path + ".to", DashboardQueryLimits.MaxTokenLength); break;
                case "zone": zone = OptionalString(p.Value, path + ".zone", DashboardQueryLimits.MaxTokenLength); break;
                default: throw Unknown(p.Name);
            }
        }
        return new DashboardTimeSpec(from ?? throw new KeelQueryException($"'{path}.from' is required."), to, zone);
    }

    private static void Variables(JsonElement e, Dictionary<string, IReadOnlyList<string>> into)
    {
        if (e.ValueKind == JsonValueKind.Null) return;
        foreach (var p in Properties(e, "variables"))
        {
            if (into.Count == DashboardQueryLimits.MaxVariables) throw new KeelQueryException($"At most {DashboardQueryLimits.MaxVariables} variables.");
            if (p.Name.Length is 0 or > DashboardQueryLimits.MaxNameLength) throw new KeelQueryException("Invalid variable name.");
            if (p.Value.ValueKind != JsonValueKind.Array) throw new KeelQueryException("Variable values must be arrays of strings.");
            var values = new List<string>();
            foreach (var v in p.Value.EnumerateArray())
            {
                if (v.ValueKind != JsonValueKind.String || v.GetString() is not { } s || s.Length > DashboardQueryLimits.MaxValueLength)
                    throw new KeelQueryException("Variable values must be arrays of strings.");
                if (values.Count == DashboardQueryLimits.MaxVariableValues)
                    throw new KeelQueryException($"At most {DashboardQueryLimits.MaxVariableValues} values per variable.");
                values.Add(s);
            }
            into[p.Name] = values;
        }
    }

    private static DashboardContextRef Context(JsonElement e)
    {
        string? entity = null;
        Guid? id = null;
        foreach (var p in Properties(e, "context"))
        {
            switch (p.Name)
            {
                case "entity": entity = String(p.Value, "context.entity"); break;
                case "id":
                    id = p.Value.ValueKind == JsonValueKind.String && p.Value.TryGetGuid(out var g) ? g
                        : throw new KeelQueryException("'context.id' must be an object id.");
                    break;
                default: throw Unknown(p.Name);
            }
        }
        if (entity is null || id is null) throw new KeelQueryException("'context' needs 'entity' and 'id'.");
        return new DashboardContextRef(entity, id.Value);
    }

    private static List<DashboardQueryItem> Queries(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Array) throw new KeelQueryException("'queries' must be an array.");
        if (e.GetArrayLength() > DashboardQueryLimits.MaxQueries) throw new KeelQueryException($"At most {DashboardQueryLimits.MaxQueries} queries.");
        var list = new List<DashboardQueryItem>();
        foreach (var item in e.EnumerateArray())
        {
            string? widget = null;
            int? width = null;
            JsonElement? query = null;
            DashboardTimeSpec? time = null;
            foreach (var p in Properties(item, "queries[]"))
            {
                switch (p.Name)
                {
                    case "widget": widget = String(p.Value, "widget", DashboardQueryLimits.MaxNameLength); break;
                    case "width": width = p.Value.ValueKind == JsonValueKind.Null ? null : Int(p.Value, "width", 1, 100_000); break;
                    case "query": query = p.Value.Clone(); break;
                    case "time": time = p.Value.ValueKind == JsonValueKind.Null ? null : Time(p.Value, "queries[].time"); break;
                    default: throw Unknown(p.Name);
                }
            }
            if (widget is null || query is null) throw new KeelQueryException("Every query needs 'widget' and 'query'.");
            var reference = query.Value.ValueKind == JsonValueKind.Object && query.Value.TryGetProperty("ref", out var r)
                && r.ValueKind == JsonValueKind.String && r.GetString() is { Length: > 0 and <= DashboardQueryLimits.MaxNameLength } s ? s : "";
            list.Add(new DashboardQueryItem(widget, reference, width, query.Value, time));
        }
        return list;
    }
}
