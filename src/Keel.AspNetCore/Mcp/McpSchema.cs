using System.Text.Json;

namespace Keel.AspNetCore.Mcp;

/// <summary>Small JSON Schema writers for tool input schemas (<c>type: object</c>, <c>additionalProperties: false</c>).</summary>
internal static class McpSchema
{
    public static Action<Utf8JsonWriter> Object(string[] required, params Action<Utf8JsonWriter>[] properties) => w =>
    {
        w.WriteStartObject();
        w.WriteString("type", "object");
        w.WriteStartObject("properties");
        foreach (var p in properties) p(w);
        w.WriteEndObject();
        if (required.Length > 0)
        {
            w.WriteStartArray("required");
            foreach (var r in required) w.WriteStringValue(r);
            w.WriteEndArray();
        }
        w.WriteBoolean("additionalProperties", false);
        w.WriteEndObject();
    };

    public static Action<Utf8JsonWriter> Enum(string name, string description, IReadOnlyList<string> values) => w =>
    {
        w.WriteStartObject(name);
        w.WriteString("type", "string");
        w.WriteString("description", description);
        w.WriteStartArray("enum");
        foreach (var v in values) w.WriteStringValue(v);
        w.WriteEndArray();
        w.WriteEndObject();
    };

    public static Action<Utf8JsonWriter> String(string name, string description, string? format = null, int? maxLength = null) => w =>
    {
        w.WriteStartObject(name);
        w.WriteString("type", "string");
        w.WriteString("description", description);
        if (format is not null) w.WriteString("format", format);
        if (maxLength is { } max) w.WriteNumber("maxLength", max);
        w.WriteEndObject();
    };

    public static Action<Utf8JsonWriter> Integer(string name, string description, int minimum, int maximum, int? @default = null) => w =>
    {
        w.WriteStartObject(name);
        w.WriteString("type", "integer");
        w.WriteString("description", description);
        w.WriteNumber("minimum", minimum);
        w.WriteNumber("maximum", maximum);
        if (@default is { } d) w.WriteNumber("default", d);
        w.WriteEndObject();
    };

    /// <summary>A free-form JSON object (criteria, values, parameters): validated by the REST layer it is forwarded to.</summary>
    public static Action<Utf8JsonWriter> AnyObject(string name, string description) => w =>
    {
        w.WriteStartObject(name);
        w.WriteString("type", "object");
        w.WriteString("description", description);
        w.WriteEndObject();
    };

    public static Action<Utf8JsonWriter> Array(string name, string description, Action<Utf8JsonWriter> writeItems, int? maxItems = null) => w =>
    {
        w.WriteStartObject(name);
        w.WriteString("type", "array");
        w.WriteString("description", description);
        w.WritePropertyName("items");
        writeItems(w);
        if (maxItems is { } max) w.WriteNumber("maxItems", max);
        w.WriteEndObject();
    };

    public static void StringItem(Utf8JsonWriter w)
    {
        w.WriteStartObject();
        w.WriteString("type", "string");
        w.WriteEndObject();
    }

    public static void GuidItem(Utf8JsonWriter w)
    {
        w.WriteStartObject();
        w.WriteString("type", "string");
        w.WriteString("format", "uuid");
        w.WriteEndObject();
    }

    /// <summary>An object item with string-typed properties (<c>{"field":..,"fn":..}</c>); <paramref name="required"/> are required.</summary>
    public static Action<Utf8JsonWriter> ObjectItem(string[] required, params (string Name, string Type)[] properties) => w =>
    {
        w.WriteStartObject();
        w.WriteString("type", "object");
        w.WriteStartObject("properties");
        foreach (var (name, type) in properties)
        {
            w.WriteStartObject(name);
            w.WriteString("type", type);
            w.WriteEndObject();
        }
        w.WriteEndObject();
        w.WriteStartArray("required");
        foreach (var r in required) w.WriteStringValue(r);
        w.WriteEndArray();
        w.WriteEndObject();
    };

    /// <summary>The <c>$version</c> of an object (string or integer), sent as <c>If-Match</c>.</summary>
    public static Action<Utf8JsonWriter> Version(string description) => w =>
    {
        w.WriteStartObject("version");
        w.WriteStartArray("type");
        w.WriteStringValue("string");
        w.WriteStringValue("integer");
        w.WriteEndArray();
        w.WriteString("description", description);
        w.WriteEndObject();
    };
}
