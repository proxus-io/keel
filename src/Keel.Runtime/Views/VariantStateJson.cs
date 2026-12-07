using System.Text;
using System.Text.Json;
using Keel.Metadata;
using Keel.Query;
using Keel.Runtime.Json;
using Keel.Runtime.Query;
using Keel.Runtime.Security;

namespace Keel.Runtime.Views;

/// <summary>
/// Strict validation of a saved list view variant state (stored as is when valid):
/// <c>{"v":1,"filter":Criteria|null,"search":"","sort":[{"field":"Price","desc":true}],"groupBy":"Status"|null,
/// "columns":[{"id":"Name","visible":true,"width":180,"pin":"left"}],"columnFilters":{...},"totals":[{"field":"Price","fn":"sum"}],
/// "advancedFilter":{...}}</c>.
/// Every property is optional except <c>v</c>; <c>columns</c> is in display order, <c>pin</c> is <c>left</c> or <c>right</c>, <c>totals</c> are the
/// footer aggregates (validated like query aggregates: readable field, function valid for its type).
/// Filter, sort and group fields are resolved with the caller's permissions, so unknown and unreadable fields fail with the same
/// message (no existence oracle). <c>columns[].id</c> is not checked (clients drop unknown ones); <c>columnFilters</c> and
/// <c>advancedFilter</c> (the filter builder's tree; its compiled criteria is part of <c>filter</c>) are opaque UI models (depth-limited,
/// never evaluated). Queries re-check everything when the variant is applied.
/// </summary>
public static class VariantStateJson
{
    public const int MaxBytes = 16 * 1024;
    public const int MaxVariantsPerView = 50;
    public const int MaxNameLength = 100;
    public const int MaxColumns = 200;
    public const int MaxSort = 8;
    public const int MaxOpaqueDepth = 8;
    public const int MaxTotals = 32;

    /// <summary>Validates <paramref name="utf8Json"/> for <paramref name="entity"/>; throws <see cref="CriteriaFormatException"/> or <see cref="KeelQueryException"/> (400).</summary>
    public static void Validate(ReadOnlySpan<byte> utf8Json, FieldResolver resolver, EntityDescriptor entity, EntityPermissions permissions,
        CriteriaContext context)
    {
        if (utf8Json.Length > MaxBytes) throw new CriteriaFormatException($"The variant state exceeds {MaxBytes} bytes.", "$");
        var reader = new Utf8JsonReader(utf8Json, new JsonReaderOptions { MaxDepth = MaxOpaqueDepth + 4 });
        JsonReading.Start(ref reader);
        JsonReading.Expect(ref reader, JsonTokenType.StartObject, "$", "an object");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var version = false;
        while (true)
        {
            JsonReading.Next(ref reader, "$");
            if (reader.TokenType == JsonTokenType.EndObject) break;
            var name = JsonReading.ReadPropertyName(ref reader, "$");
            var path = "$." + name;
            if (!seen.Add(name)) throw new CriteriaFormatException("Duplicate property.", path);
            JsonReading.Next(ref reader, path);
            switch (name)
            {
                case "v":
                    if (reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out var v) || v != 1)
                        throw new CriteriaFormatException("Unsupported variant state version (expected 1).", path);
                    version = true;
                    break;
                case "filter":
                    if (reader.TokenType == JsonTokenType.Null) break;
                    CriteriaWalker.Validate(resolver, entity, CriteriaJson.Read(ref reader), permissions, context);
                    break;
                case "search":
                    JsonReading.ReadString(ref reader, path);
                    break;
                case "groupBy":
                    if (reader.TokenType == JsonTokenType.Null) break;
                    resolver.Resolve(entity, JsonReading.ReadString(ref reader, path), permissions, FieldUsage.Group);
                    break;
                case "sort":
                    ReadSort(ref reader, path, resolver, entity, permissions);
                    break;
                case "columns":
                    ReadColumns(ref reader, path);
                    break;
                case "totals":
                    ReadTotals(ref reader, path, resolver, entity, permissions);
                    break;
                case "columnFilters":
                case "advancedFilter":
                    JsonReading.Expect(ref reader, JsonTokenType.StartObject, path, "an object");
                    SkipOpaque(ref reader, path);
                    break;
                default:
                    throw new CriteriaFormatException("Unknown property.", path);
            }
        }
        JsonReading.End(ref reader);
        if (!version) throw new CriteriaFormatException("Missing 'v'.", "$");
    }

    /// <summary>A variant name: 1..100 characters, trimmed, no control characters.</summary>
    public static string? NameError(string? name) =>
        name is null || name.Trim().Length == 0 ? "The name is required."
        : name.Length > MaxNameLength ? $"The name exceeds {MaxNameLength} characters."
        : name != name.Trim() || name.Any(char.IsControl) ? "The name has leading / trailing spaces or control characters."
        : null;

    private static void ReadSort(ref Utf8JsonReader reader, string path, FieldResolver resolver, EntityDescriptor entity, EntityPermissions permissions)
    {
        JsonReading.Expect(ref reader, JsonTokenType.StartArray, path, "an array");
        var count = 0;
        while (true)
        {
            JsonReading.Next(ref reader, path);
            if (reader.TokenType == JsonTokenType.EndArray) return;
            var item = $"{path}[{count}]";
            if (++count > MaxSort) throw new CriteriaFormatException($"More than {MaxSort} sort fields.", path);
            JsonReading.Expect(ref reader, JsonTokenType.StartObject, item, "an object");
            string? field = null;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (true)
            {
                JsonReading.Next(ref reader, item);
                if (reader.TokenType == JsonTokenType.EndObject) break;
                var name = JsonReading.ReadPropertyName(ref reader, item);
                if (!seen.Add(name)) throw new CriteriaFormatException("Duplicate property.", item + "." + name);
                JsonReading.Next(ref reader, item);
                if (name == "field") field = JsonReading.ReadString(ref reader, item + ".field");
                else if (name == "desc")
                {
                    if (reader.TokenType is not (JsonTokenType.True or JsonTokenType.False))
                        throw new CriteriaFormatException("Expected a boolean.", item + ".desc");
                }
                else throw new CriteriaFormatException("Unknown property.", item + "." + name);
            }
            if (field is null) throw new CriteriaFormatException("Missing 'field'.", item);
            resolver.Resolve(entity, field, permissions, FieldUsage.Sort);
        }
    }

    private static void ReadTotals(ref Utf8JsonReader reader, string path, FieldResolver resolver, EntityDescriptor entity, EntityPermissions permissions)
    {
        JsonReading.Expect(ref reader, JsonTokenType.StartArray, path, "an array");
        var count = 0;
        while (true)
        {
            JsonReading.Next(ref reader, path);
            if (reader.TokenType == JsonTokenType.EndArray) return;
            var item = $"{path}[{count}]";
            if (++count > MaxTotals) throw new CriteriaFormatException($"More than {MaxTotals} totals.", path);
            JsonReading.Expect(ref reader, JsonTokenType.StartObject, item, "an object");
            string? field = null;
            AggregateFunction? fn = null;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (true)
            {
                JsonReading.Next(ref reader, item);
                if (reader.TokenType == JsonTokenType.EndObject) break;
                var name = JsonReading.ReadPropertyName(ref reader, item);
                if (!seen.Add(name)) throw new CriteriaFormatException("Duplicate property.", item + "." + name);
                JsonReading.Next(ref reader, item);
                if (name == "field") field = JsonReading.ReadString(ref reader, item + ".field");
                else if (name == "fn")
                    fn = ViewRules.ParseSummary(JsonReading.ReadString(ref reader, item + ".fn"))
                        ?? throw new CriteriaFormatException("Expected count, sum, min, max or avg.", item + ".fn");
                else throw new CriteriaFormatException("Unknown property.", item + "." + name);
            }
            if (field is null || fn is null) throw new CriteriaFormatException("Missing 'field' or 'fn'.", item);
            // Same checks as a query aggregate: unknown and unreadable fields fail alike, then the function must suit the type.
            FieldResolver.CheckAggregate(resolver.Resolve(entity, field, permissions, FieldUsage.Aggregate), fn.Value);
        }
    }

    private static void ReadColumns(ref Utf8JsonReader reader, string path)
    {
        JsonReading.Expect(ref reader, JsonTokenType.StartArray, path, "an array");
        var count = 0;
        while (true)
        {
            JsonReading.Next(ref reader, path);
            if (reader.TokenType == JsonTokenType.EndArray) return;
            var item = $"{path}[{count}]";
            if (++count > MaxColumns) throw new CriteriaFormatException($"More than {MaxColumns} columns.", path);
            JsonReading.Expect(ref reader, JsonTokenType.StartObject, item, "an object");
            var hasId = false;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (true)
            {
                JsonReading.Next(ref reader, item);
                if (reader.TokenType == JsonTokenType.EndObject) break;
                var name = JsonReading.ReadPropertyName(ref reader, item);
                var p = item + "." + name;
                if (!seen.Add(name)) throw new CriteriaFormatException("Duplicate property.", p);
                JsonReading.Next(ref reader, p);
                switch (name)
                {
                    case "id":
                        if (JsonReading.ReadString(ref reader, p).Length is 0 or > 256) throw new CriteriaFormatException("Invalid column id.", p);
                        hasId = true;
                        break;
                    case "visible":
                        if (reader.TokenType is not (JsonTokenType.True or JsonTokenType.False))
                            throw new CriteriaFormatException("Expected a boolean.", p);
                        break;
                    case "pin":
                        if (JsonReading.ReadString(ref reader, p) is not ("left" or "right"))
                            throw new CriteriaFormatException("Expected 'left' or 'right'.", p);
                        break;
                    case "width":
                        if (reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out var w) || w is < ViewRules.MinWidth or > ViewRules.MaxWidth)
                            throw new CriteriaFormatException($"Expected a width between {ViewRules.MinWidth} and {ViewRules.MaxWidth}.", p);
                        break;
                    default:
                        throw new CriteriaFormatException("Unknown property.", p);
                }
            }
            if (!hasId) throw new CriteriaFormatException("Missing 'id'.", item);
        }
    }

    /// <summary>Skips the current object / array (the reader's MaxDepth bounds nesting); strings are checked for storability.</summary>
    private static void SkipOpaque(ref Utf8JsonReader reader, string path)
    {
        var depth = reader.CurrentDepth;
        while (true)
        {
            JsonReading.Next(ref reader, path);
            if (reader.CurrentDepth - depth > MaxOpaqueDepth) throw new CriteriaFormatException("Too much nesting.", path);
            if (reader.TokenType == JsonTokenType.String) JsonReading.ReadString(ref reader, path);
            if (reader.TokenType is JsonTokenType.EndObject or JsonTokenType.EndArray && reader.CurrentDepth == depth) return;
        }
    }

    /// <summary>A variant request body: strict <c>{"name":"..","isDefault":false,"state":{..}}</c>; the state's raw bytes are returned unvalidated.</summary>
    public static (string? Name, bool IsDefault, byte[]? State) ParseRequest(ReadOnlySpan<byte> json)
    {
        var reader = new Utf8JsonReader(json, new JsonReaderOptions { MaxDepth = MaxOpaqueDepth + 8 });
        JsonReading.Start(ref reader);
        JsonReading.Expect(ref reader, JsonTokenType.StartObject, "$", "an object");
        string? name = null;
        var isDefault = false;
        byte[]? state = null;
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
                case "name":
                    name = JsonReading.ReadString(ref reader, path);
                    break;
                case "isDefault":
                    if (reader.TokenType is not (JsonTokenType.True or JsonTokenType.False)) throw new CriteriaFormatException("Expected a boolean.", path);
                    isDefault = reader.GetBoolean();
                    break;
                case "state":
                {
                    JsonReading.Expect(ref reader, JsonTokenType.StartObject, path, "an object");
                    var start = (int)reader.TokenStartIndex;
                    try
                    {
                        reader.Skip();
                    }
                    catch (JsonException ex)
                    {
                        throw new CriteriaFormatException("Malformed JSON.", path, ex);
                    }
                    state = json[start..(int)reader.BytesConsumed].ToArray();
                    break;
                }
                default:
                    throw new CriteriaFormatException("Unknown property.", path);
            }
        }
        JsonReading.End(ref reader);
        return (name, isDefault, state);
    }

    /// <summary>Convenience overload for tests.</summary>
    public static void Validate(string json, FieldResolver resolver, EntityDescriptor entity, EntityPermissions permissions, CriteriaContext context) =>
        Validate(Encoding.UTF8.GetBytes(json), resolver, entity, permissions, context);
}
