using System.Text.Json;
using Keel.Runtime.Json;

namespace Keel.Runtime.Ai;

/// <summary>The body of <c>POST /api/ai/filter/{entityId}</c>.</summary>
public static class AiFilterRequest
{
    /// <summary>Strict body reader: <c>text</c> (string), optional <c>locale</c> / <c>timeZone</c> (strings); anything else is 400.</summary>
    public static (string? Text, string? Locale, string? TimeZone) Read(ReadOnlySpan<byte> utf8)
    {
        var reader = new Utf8JsonReader(utf8, new JsonReaderOptions { MaxDepth = 4 });
        JsonReading.Start(ref reader);
        JsonReading.Expect(ref reader, JsonTokenType.StartObject, "$", "an object");
        string? text = null, locale = null, timeZone = null;
        while (true)
        {
            JsonReading.Next(ref reader, "$");
            if (reader.TokenType == JsonTokenType.EndObject) break;
            var name = JsonReading.ReadPropertyName(ref reader, "$");
            JsonReading.Next(ref reader, "$." + name);
            var value = reader.TokenType == JsonTokenType.Null ? null : JsonReading.ReadString(ref reader, "$." + name);
            switch (name)
            {
                case "text" when text is null: text = value; break;
                case "locale" when locale is null: locale = value is { Length: <= 16 } ? value : null; break;
                case "timeZone" when timeZone is null: timeZone = value; break;
                default: throw new KeelQueryException($"Unknown or duplicate property '{(name.Length <= 32 ? name : name[..32])}'.");
            }
        }
        JsonReading.End(ref reader);
        return (text, locale, timeZone);
    }

}
