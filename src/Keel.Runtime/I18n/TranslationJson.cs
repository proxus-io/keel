using System.Text;
using System.Text.Json;
using Keel.I18n;

namespace Keel.Runtime.I18n;

/// <summary>
/// Strict reader of the translation file format <c>{"keelI18n":1,"messages":{"key":"text",...}}</c> (handwritten
/// <see cref="Utf8JsonReader"/>, no serializer): unknown properties, non-string texts, duplicate keys, empty keys and texts over 2000
/// characters are errors. The same rules are applied at build time to module files (KEEL028).
/// </summary>
public static class TranslationJson
{
    public const int MaxTextLength = 2000;
    public const int MaxKeyLength = 300;

    public static TranslationSet Parse(string locale, string json)
    {
        var normalized = TranslationCatalog.Normalize(locale) ?? throw new FormatException($"Invalid locale '{locale}'.");
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(json), new JsonReaderOptions { CommentHandling = JsonCommentHandling.Disallow });
        var entries = new List<TranslationEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        bool version = false, messages = false;
        try
        {
            Expect(ref reader, JsonTokenType.StartObject);
            while (Read(ref reader) && reader.TokenType == JsonTokenType.PropertyName)
            {
                var name = reader.GetString();
                Read(ref reader);
                switch (name)
                {
                    case "keelI18n":
                        if (reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out var v) || v != 1)
                            throw new FormatException("'keelI18n' must be 1.");
                        version = true;
                        break;
                    case "messages":
                        if (reader.TokenType != JsonTokenType.StartObject) throw new FormatException("'messages' must be an object.");
                        while (Read(ref reader) && reader.TokenType == JsonTokenType.PropertyName)
                        {
                            var key = reader.GetString()!;
                            Read(ref reader);
                            if (reader.TokenType != JsonTokenType.String) throw new FormatException($"The text of '{key}' must be a string.");
                            var text = reader.GetString()!;
                            if (key.Length is 0 or > MaxKeyLength) throw new FormatException("A key is empty or too long.");
                            if (text.Length > MaxTextLength) throw new FormatException($"The text of '{key}' exceeds {MaxTextLength} characters.");
                            if (!seen.Add(key)) throw new FormatException($"Duplicate key '{key}'.");
                            entries.Add(new TranslationEntry(key, text));
                        }
                        messages = true;
                        break;
                    default:
                        throw new FormatException($"Unknown property '{name}'.");
                }
            }
            if (reader.TokenType != JsonTokenType.EndObject || reader.Read()) throw new FormatException("Unexpected content.");
        }
        catch (JsonException ex)
        {
            throw new FormatException("Malformed JSON: " + ex.Message, ex);
        }
        if (!version || !messages) throw new FormatException("A translation file needs 'keelI18n' and 'messages'.");
        return new TranslationSet(normalized, entries);
    }

    private static bool Read(ref Utf8JsonReader reader) => reader.Read() ? true : throw new FormatException("Unexpected end of JSON.");

    private static void Expect(ref Utf8JsonReader reader, JsonTokenType type)
    {
        if (!reader.Read() || reader.TokenType != type) throw new FormatException($"Expected {type}.");
    }
}
