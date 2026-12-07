using System.Buffers;
using System.Text.Json;
using Keel.Runtime.Json;

namespace Keel.Runtime.Dashboards;

/// <summary>Token-level helpers of the strict dashboard reader: properties (unknown / duplicate ⇒ error with the path), primitives, raw JSON.</summary>
public static partial class DashboardJson
{
    /// <summary>JSON nesting the reader accepts (criteria in widget queries nest up to <see cref="JsonLimits.MaxDepth"/> levels).</summary>
    internal static readonly JsonReaderOptions ReaderOptions = new() { MaxDepth = JsonLimits.MaxDepth * 2 + 24 };

    /// <summary>The source bytes of a parse (raw values are sliced from them).</summary>
    private sealed class Source(byte[] bytes)
    {
        public byte[] Bytes { get; } = bytes;
    }

    private static CriteriaFormatException Bad(string message, string path) => new(message, path);

    /// <summary>Advances to the next property of the current object: false at its end; else the name (duplicates fail) with the reader on the value.</summary>
    private static bool NextProperty(ref Utf8JsonReader r, string path, HashSet<string> seen, out string name, out string child)
    {
        JsonReading.Next(ref r, path);
        if (r.TokenType == JsonTokenType.EndObject)
        {
            name = child = "";
            return false;
        }
        name = JsonReading.ReadPropertyName(ref r, path);
        if (!seen.Add(name)) throw Bad($"Duplicate property '{Clip(name)}'.", path);
        child = path + "." + name;
        JsonReading.Next(ref r, child);
        return true;
    }

    private static CriteriaFormatException Unknown(string name, string path) => Bad($"Unknown property '{Clip(name)}'.", path);

    private static string Clip(string s) => s.Length <= 64 ? s : s[..64] + "…";

    private static void StartObject(ref Utf8JsonReader r, string path) =>
        JsonReading.Expect(ref r, JsonTokenType.StartObject, path, "an object");

    private static string Str(ref Utf8JsonReader r, string path) => JsonReading.ReadString(ref r, path);

    private static bool Bool(ref Utf8JsonReader r, string path) => r.TokenType switch
    {
        JsonTokenType.True => true,
        JsonTokenType.False => false,
        _ => throw Bad("Expected true or false.", path),
    };

    private static int Int(ref Utf8JsonReader r, string path) =>
        r.TokenType == JsonTokenType.Number && r.TryGetInt32(out var v) ? v : throw Bad("Expected a whole number.", path);

    private static double Num(ref Utf8JsonReader r, string path) =>
        r.TokenType == JsonTokenType.Number && r.TryGetDouble(out var v) && double.IsFinite(v) ? v : throw Bad("Expected a number.", path);

    private static double? NumOrNull(ref Utf8JsonReader r, string path) => r.TokenType == JsonTokenType.Null ? null : Num(ref r, path);

    private static List<string> StrList(ref Utf8JsonReader r, string path, int max)
    {
        JsonReading.Expect(ref r, JsonTokenType.StartArray, path, "an array of strings");
        var list = new List<string>();
        while (true)
        {
            var item = $"{path}[{list.Count}]";
            JsonReading.Next(ref r, item);
            if (r.TokenType == JsonTokenType.EndArray) return list;
            if (list.Count >= max) throw Bad($"At most {max} entries.", path);
            list.Add(Str(ref r, item));
        }
    }

    /// <summary>Iterates an array of objects: call with the reader on StartArray; returns false at its end, else positions on the item.</summary>
    private static bool NextItem(ref Utf8JsonReader r, string path, ref int index, int max, out string item)
    {
        if (index < 0)
        {
            JsonReading.Expect(ref r, JsonTokenType.StartArray, path, "an array");
            index = 0;
        }
        item = $"{path}[{index}]";
        JsonReading.Next(ref r, item);
        if (r.TokenType == JsonTokenType.EndArray) return false;
        if (index >= max) throw Bad($"At most {max} entries.", path);
        index++;
        return true;
    }

    /// <summary>A plain string or an object of language tag → text (at most <see cref="DashboardRules.MaxLanguages"/> entries).</summary>
    private static LocalText Local(ref Utf8JsonReader r, string path)
    {
        if (r.TokenType == JsonTokenType.String) return LocalText.Of(Str(ref r, path));
        if (r.TokenType != JsonTokenType.StartObject) throw Bad("Expected a string or an object of language → text.", path);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<KeyValuePair<string, string>>();
        while (NextProperty(ref r, path, seen, out var tag, out var child))
        {
            if (!DashboardRules.IsLanguageTag(tag)) throw Bad($"'{Clip(tag)}' is not a language tag.", path);
            if (entries.Count >= DashboardRules.MaxLanguages) throw Bad($"At most {DashboardRules.MaxLanguages} languages.", path);
            entries.Add(new(tag, Str(ref r, child)));
        }
        if (entries.Count == 0) throw Bad("At least one language.", path);
        return new LocalText { ByLanguage = entries };
    }

    /// <summary>The current value (object, or any value when <paramref name="objectOnly"/> is false) as canonical compact JSON.</summary>
    private static string Raw(ref Utf8JsonReader r, string path, Source source, int maxBytes, bool objectOnly = true)
    {
        if (objectOnly) StartObject(ref r, path);
        var start = (int)r.TokenStartIndex;
        try
        {
            r.Skip();
        }
        catch (JsonException ex)
        {
            throw new CriteriaFormatException("Malformed JSON.", path, ex);
        }
        var length = (int)r.BytesConsumed - start;
        if (length > maxBytes * 2L) throw Bad($"Exceeds {maxBytes} bytes.", path);
        var canonical = Canonical(source.Bytes.AsMemory(start, length), path);
        if (canonical.Length > maxBytes) throw Bad($"Exceeds {maxBytes} bytes.", path);
        return canonical;
    }

    /// <summary>Compact JSON of <paramref name="json"/> (whitespace removed, values as written).</summary>
    internal static string Canonical(ReadOnlyMemory<byte> json, string path)
    {
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = ReaderOptions.MaxDepth });
            var buffer = new ArrayBufferWriter<byte>(json.Length);
            using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = WriterEncoder, MaxDepth = ReaderOptions.MaxDepth }))
                document.RootElement.WriteTo(w);
            return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
        }
        catch (JsonException ex)
        {
            throw new CriteriaFormatException("Malformed JSON.", path, ex);
        }
    }
}
