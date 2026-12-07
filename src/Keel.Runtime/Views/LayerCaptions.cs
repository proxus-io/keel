using System.Text.Json;
using Keel.Runtime.Json;
using Keel.Runtime.Settings;

namespace Keel.Runtime.Views;

/// <summary>
/// Per-locale captions of view layers: a caption in a diff is a string (one text for every language) or an object of BCP-47 tags to
/// texts (<c>{"en":"Pricing","tr":"Fiyatlandırma"}</c>, 1..<see cref="MaxLocales"/> entries, tags stored in canonical case, each text at
/// most <see cref="ViewRules.MaxCaptionLength"/> characters). The caller's caption is the exact tag, then its language, then the
/// fallback: the <c>en</c> entry, else the first entry.
/// </summary>
public static class LayerCaptions
{
    public const int MaxLocales = 16;

    /// <summary>Reads a caption object (the reader is on its <c>StartObject</c>); <paramref name="fallback"/> is the <c>en</c> or first text.</summary>
    public static IReadOnlyDictionary<string, string> Read(ref Utf8JsonReader reader, string path, out string fallback)
    {
        var captions = new Dictionary<string, string>(StringComparer.Ordinal);
        string? first = null;
        while (true)
        {
            JsonReading.Next(ref reader, path);
            if (reader.TokenType == JsonTokenType.EndObject) break;
            var name = JsonReading.ReadPropertyName(ref reader, path);
            var tag = LocaleTag.Normalize(name);
            var at = path + "." + ViewRules.Clip(name);
            if (tag is null)
                throw new CriteriaFormatException($"'{ViewRules.Clip(name)}' is not a language tag.", path);
            JsonReading.Next(ref reader, at);
            var text = JsonReading.ReadString(ref reader, at);
            if (text.Length > ViewRules.MaxCaptionLength)
                throw new CriteriaFormatException($"Caption exceeds {ViewRules.MaxCaptionLength} characters.", at);
            if (!captions.TryAdd(tag, text)) throw new CriteriaFormatException($"Duplicate language '{tag}'.", path);
            if (captions.Count > MaxLocales) throw new CriteriaFormatException($"At most {MaxLocales} languages per caption.", path);
            first ??= text;
        }
        if (first is null) throw new CriteriaFormatException("A caption object needs at least one language.", path);
        fallback = captions.TryGetValue("en", out var en) ? en : first;
        return captions;
    }

    /// <summary>Writes <paramref name="caption"/> as <paramref name="captions"/> (an object) when present, else as a string.</summary>
    public static void Write(Utf8JsonWriter w, string? caption, IReadOnlyDictionary<string, string>? captions)
    {
        ArgumentNullException.ThrowIfNull(w);
        if (captions is null)
        {
            if (caption is null) w.WriteNullValue(); else w.WriteStringValue(caption);
            return;
        }
        w.WriteStartObject();
        foreach (var (tag, text) in captions) w.WriteString(tag, text);
        w.WriteEndObject();
    }

    /// <summary>The caption for <paramref name="locale"/>: exact tag, then its language, then <paramref name="fallback"/>.</summary>
    public static string? Resolve(IReadOnlyDictionary<string, string>? captions, string? locale, string? fallback)
    {
        if (captions is null || string.IsNullOrEmpty(locale)) return fallback;
        if (LocaleTag.Normalize(locale) is not { } tag) return fallback;
        if (captions.TryGetValue(tag, out var exact)) return exact;
        var dash = tag.IndexOf('-', StringComparison.Ordinal);
        return dash > 0 && captions.TryGetValue(tag[..dash], out var language) ? language : fallback;
    }
}
