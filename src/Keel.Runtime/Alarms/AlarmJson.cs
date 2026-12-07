using System.Text.Json;
using Keel.Runtime.Json;

namespace Keel.Runtime.Alarms;

/// <summary>A parsed alarm command body: an optional comment and, for shelving, the duration.</summary>
public sealed record AlarmCommand(string? Comment, int? Minutes);

/// <summary>
/// Strict readers of the alarm command bodies (unknown or duplicate properties are 400): <c>{"comment"?:string}</c> (acknowledge),
/// <c>{"comment":string}</c> (comment), <c>{"minutes":int,"comment"?:string}</c> (shelve). Comments: control characters other than
/// line breaks removed, trimmed, 1..<see cref="MaxCommentLength"/> characters of storable text.
/// </summary>
public static class AlarmJson
{
    public const int MaxBodyBytes = 8 * 1024;
    public const int MaxCommentLength = 1000;

    public static AlarmCommand Parse(ReadOnlySpan<byte> json, bool commentRequired, bool minutesRequired, int maxMinutes)
    {
        string? comment = null;
        int? minutes = null;
        if (!json.Trim(" \t\r\n"u8).IsEmpty)
        {
            var reader = new Utf8JsonReader(json, new JsonReaderOptions { MaxDepth = 4 });
            JsonReading.Start(ref reader);
            JsonReading.Expect(ref reader, JsonTokenType.StartObject, "$", "an object");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (true)
            {
                JsonReading.Next(ref reader, "$");
                if (reader.TokenType == JsonTokenType.EndObject) break;
                var name = JsonReading.ReadPropertyName(ref reader, "$");
                if (!seen.Add(name)) throw new KeelQueryException($"Duplicate property '{name}'.") { Field = name };
                JsonReading.Next(ref reader, "$." + name);
                switch (name)
                {
                    case "comment":
                        comment = reader.TokenType == JsonTokenType.Null ? null : Comment(JsonReading.ReadString(ref reader, "$.comment"));
                        break;
                    case "minutes" when minutesRequired:
                        if (reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out var m) || m < 1 || m > maxMinutes)
                            throw new KeelQueryException($"'minutes' must be a whole number from 1 to {maxMinutes}.") { Field = "minutes" };
                        minutes = m;
                        break;
                    default:
                        throw new KeelQueryException($"Unknown property '{name}'.") { Field = name };
                }
            }
            JsonReading.End(ref reader);
        }
        if (commentRequired && comment is null) throw new KeelQueryException("'comment' is required.") { Field = "comment" };
        if (minutesRequired && minutes is null) throw new KeelQueryException("'minutes' is required.") { Field = "minutes" };
        return new AlarmCommand(comment, minutes);
    }

    /// <summary>A comment: control characters other than line breaks removed, trimmed; empty ⇒ null; too long or not storable ⇒ 400.</summary>
    public static string? Comment(string value)
    {
        if (!Text.KeelText.IsStorable(value)) throw new KeelQueryException(Text.KeelText.NotStorableMessage) { Field = "comment" };
        var text = new string([.. value.Where(c => c == '\n' || !char.IsControl(c))]).Trim();
        if (text.Length > MaxCommentLength) throw new KeelQueryException($"The comment exceeds {MaxCommentLength} characters.") { Field = "comment" };
        return text.Length == 0 ? null : text;
    }

    /// <summary>A JSON object of string values (message placeholders of entity rules).</summary>
    public static string WriteValues(IEnumerable<KeyValuePair<string, string?>> values)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>(128);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            foreach (var (k, v) in values)
                if (v is null) w.WriteNull(k); else w.WriteString(k, v);
            w.WriteEndObject();
        }
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>A JSON array of strings (set-membership parameters).</summary>
    public static string WriteStrings(IEnumerable<string> values)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>(128);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartArray();
            foreach (var v in values) w.WriteStringValue(v);
            w.WriteEndArray();
        }
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>Reads <see cref="WriteValues"/> output; malformed input yields an empty map (stored data never fails a request).</summary>
    public static Dictionary<string, string?> ReadValues(string? json)
    {
        var result = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(json)) return result;
        try
        {
            var reader = new Utf8JsonReader(System.Text.Encoding.UTF8.GetBytes(json));
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return result;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var name = reader.GetString()!;
                reader.Read();
                result[name] = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
                if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray) reader.Skip();
            }
        }
        catch (JsonException)
        {
            result.Clear();
        }
        return result;
    }
}
