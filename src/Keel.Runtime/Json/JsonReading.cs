using System.Buffers;
using System.Text;
using System.Text.Json;

namespace Keel.Runtime.Json;

/// <summary>Shared helpers for the handwritten, limit-enforcing JSON readers.</summary>
internal static class JsonReading
{
    public static void Next(ref Utf8JsonReader reader, string path)
    {
        try
        {
            if (!reader.Read())
                throw new CriteriaFormatException("Unexpected end of JSON.", path);
        }
        catch (JsonException ex)
        {
            throw new CriteriaFormatException("Malformed JSON.", path, ex);
        }
    }

    /// <summary>Reads the current String token, enforcing <see cref="JsonLimits.MaxStringLength"/> before allocating.</summary>
    public static string ReadString(ref Utf8JsonReader reader, string path)
    {
        if (reader.TokenType != JsonTokenType.String)
            throw new CriteriaFormatException("Expected a string.", path);
        var raw = reader.HasValueSequence ? reader.ValueSequence.Length : reader.ValueSpan.Length;
        if (raw > JsonLimits.MaxStringLength * 6L)
            throw new CriteriaFormatException($"String exceeds {JsonLimits.MaxStringLength} characters.", path);
        var s = GetString(ref reader, path);
        if (s.Length > JsonLimits.MaxStringLength)
            throw new CriteriaFormatException($"String exceeds {JsonLimits.MaxStringLength} characters.", path);
        if (!Text.KeelText.IsStorable(s))
            throw new CriteriaFormatException(Text.KeelText.NotStorableMessage, path);
        return s;
    }

    /// <summary><see cref="Utf8JsonReader.GetString"/>, reporting an escaped unpaired surrogate (<c>"\ud800"</c>) as a 400.</summary>
    private static string GetString(ref Utf8JsonReader reader, string path)
    {
        try
        {
            return reader.GetString()!;
        }
        catch (InvalidOperationException ex) // CannotReadIncompleteUTF16 / invalid surrogate escapes; not a JsonException
        {
            throw new CriteriaFormatException(Text.KeelText.NotStorableMessage, path, ex);
        }
    }

    /// <summary>Reads the current Number token as invariant raw text (lossless).</summary>
    public static string ReadNumberText(ref Utf8JsonReader reader, string path)
    {
        var length = reader.HasValueSequence ? reader.ValueSequence.Length : reader.ValueSpan.Length;
        if (length > JsonLimits.MaxNumberLength)
            throw new CriteriaFormatException("Number literal is too long.", path);
        return reader.HasValueSequence
            ? Encoding.UTF8.GetString(reader.ValueSequence.ToArray())
            : Encoding.UTF8.GetString(reader.ValueSpan);
    }

    public static string ReadPropertyName(ref Utf8JsonReader reader, string path)
    {
        var raw = reader.HasValueSequence ? reader.ValueSequence.Length : reader.ValueSpan.Length;
        if (raw > 256 * 6)
            throw new CriteriaFormatException("Property name is too long.", path);
        return GetString(ref reader, path);
    }

    public static void Expect(ref Utf8JsonReader reader, JsonTokenType type, string path, string what)
    {
        if (reader.TokenType != type)
            throw new CriteriaFormatException($"Expected {what}.", path);
    }

    /// <summary>Positions a fresh reader on its first token.</summary>
    public static void Start(ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.None)
            Next(ref reader, "$");
    }

    /// <summary>Ensures nothing but whitespace follows the root value.</summary>
    public static void End(ref Utf8JsonReader reader)
    {
        bool more;
        try
        {
            more = reader.Read();
        }
        catch (JsonException ex)
        {
            throw new CriteriaFormatException("Malformed JSON.", "$", ex);
        }
        if (more)
            throw new CriteriaFormatException("Unexpected content after the root value.", "$");
    }
}
