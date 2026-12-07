using System.Text.Json;
using Keel.Runtime.I18n;
using Keel.Runtime.Json;

namespace Keel.Runtime.Branding;

/// <summary>
/// The validated design tokens of a tenant's branding. Every value is null when the tenant keeps the application default. Tokens are
/// plain values from allow-lists or strict patterns: branding can never carry CSS, markup or URLs.
/// </summary>
public sealed record BrandingSettings(string? AppName, string? PrimaryColor, string? Radius, string? Font, string? Theme)
{
    public static BrandingSettings Empty { get; } = new(null, null, null, null, null);

    public bool IsEmpty => this == Empty;
}

/// <summary>
/// Validation of branding tokens (<c>PUT /api/branding</c>): <c>appName</c> at most <see cref="MaxAppNameLength"/> characters without
/// control characters, <c>primaryColor</c> <c>#rrggbb</c> (stored lowercase), <c>radius</c> ∈ <see cref="Radii"/>, <c>font</c> ∈
/// <see cref="Fonts"/>, <c>theme</c> a preset id (<c>[a-z][a-z0-9-]{0,39}</c>; unknown presets fall back to the default in the UI).
/// Unknown or duplicate properties are 400. Images (<see cref="ImageSlots"/>) are sniffed PNG, JPEG or WebP only — never SVG.
/// </summary>
public static class BrandingRules
{
    public const int MaxAppNameLength = 60;
    public const int MaxThemeIdLength = 40;
    public const int MaxBodyBytes = 4 * 1024;

    public static IReadOnlyList<string> Radii { get; } = ["xs", "sm", "md", "lg", "xl"];

    /// <summary>Font stacks the UI maps to locally installed fonts (no web font is downloaded).</summary>
    public static IReadOnlyList<string> Fonts { get; } = ["system", "inter", "humanist", "geometric", "neo-grotesque", "rounded", "monospace"];

    public const string LogoLight = "logoLight", LogoDark = "logoDark", Favicon = "favicon";
    public static IReadOnlyList<string> ImageSlots { get; } = [LogoLight, LogoDark, Favicon];

    /// <summary>The image types a branding image may have (from the sniffed bytes).</summary>
    public static bool IsAllowedImage(string? contentType) =>
        contentType is Files.ContentSniffer.Png or Files.ContentSniffer.Jpeg or Files.ContentSniffer.WebP;

    public static bool IsColor(string? value) =>
        value is { Length: 7 } && value[0] == '#' && value.AsSpan(1).ContainsAnyExcept(HexDigits) is false;

    private static readonly System.Buffers.SearchValues<char> HexDigits =
        System.Buffers.SearchValues.Create("0123456789abcdefABCDEF");

    public static bool IsThemeId(string? value)
    {
        if (value is not { Length: > 0 and <= MaxThemeIdLength } || value[0] is < 'a' or > 'z') return false;
        foreach (var c in value)
            if (c is not ((>= 'a' and <= 'z') or (>= '0' and <= '9') or '-')) return false;
        return true;
    }

    public static bool IsAppName(string? value) =>
        value is { Length: > 0 and <= MaxAppNameLength } && Text.KeelText.IsStorable(value) && !value.Any(char.IsControl);

    /// <summary>
    /// Parses and validates a <c>PUT /api/branding</c> body: <c>{"appName","primaryColor","radius","font","theme"}</c>, each a string or
    /// null (absent = null). Every invalid value is reported (400 <see cref="KeelValidationException"/> with per-field codes); messages are
    /// in <paramref name="text"/>'s locale.
    /// </summary>
    public static BrandingSettings Parse(ReadOnlySpan<byte> json, TextSource? text = null)
    {
        text ??= TextSource.Invariant;
        var reader = new Utf8JsonReader(json, new JsonReaderOptions { MaxDepth = 4 });
        JsonReading.Start(ref reader);
        JsonReading.Expect(ref reader, JsonTokenType.StartObject, "$", "an object");
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        while (true)
        {
            JsonReading.Next(ref reader, "$");
            if (reader.TokenType == JsonTokenType.EndObject) break;
            var name = JsonReading.ReadPropertyName(ref reader, "$");
            if (name is not ("appName" or "primaryColor" or "radius" or "font" or "theme"))
                throw new KeelQueryException($"Unknown property '{name}'.") { Field = name };
            if (values.ContainsKey(name)) throw new KeelQueryException($"Duplicate property '{name}'.") { Field = name };
            JsonReading.Next(ref reader, "$." + name);
            values[name] = reader.TokenType switch
            {
                JsonTokenType.Null => null,
                JsonTokenType.String => JsonReading.ReadString(ref reader, "$." + name),
                _ => throw new KeelQueryException($"'{name}' must be a string or null.") { Field = name },
            };
        }
        JsonReading.End(ref reader);
        return Validate(values.GetValueOrDefault("appName"), values.GetValueOrDefault("primaryColor"), values.GetValueOrDefault("radius"),
            values.GetValueOrDefault("font"), values.GetValueOrDefault("theme"), text);
    }

    /// <summary>Normalizes (trim, empty ⇒ null, lowercase color) and validates the tokens; 400 lists every invalid field.</summary>
    public static BrandingSettings Validate(string? appName, string? primaryColor, string? radius, string? font, string? theme, TextSource? text = null)
    {
        text ??= TextSource.Invariant;
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var codes = new Dictionary<string, string[]>(StringComparer.Ordinal);
        void Fail(string field, string code, params ReadOnlySpan<(string Name, string Value)> args)
        {
            errors[field] = [text.Message(code, MessageCodes.Template(code), args)];
            codes[field] = [code];
        }
        appName = Normalize(appName);
        primaryColor = Normalize(primaryColor)?.ToLowerInvariant();
        radius = Normalize(radius);
        font = Normalize(font);
        theme = Normalize(theme);
        if (appName is not null && !IsAppName(appName))
            Fail("appName", MessageCodes.BrandingText, ("max", MaxAppNameLength.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        if (primaryColor is not null && !IsColor(primaryColor)) Fail("primaryColor", MessageCodes.BrandingColor);
        if (radius is not null && !Radii.Contains(radius, StringComparer.Ordinal)) Fail("radius", MessageCodes.BrandingChoice, ("value", Clip(radius)));
        if (font is not null && !Fonts.Contains(font, StringComparer.Ordinal)) Fail("font", MessageCodes.BrandingChoice, ("value", Clip(font)));
        if (theme is not null && !IsThemeId(theme)) Fail("theme", MessageCodes.BrandingChoice, ("value", Clip(theme)));
        if (errors.Count > 0) throw new KeelValidationException(errors, codes, text.Message(MessageCodes.ValidationFailed, MessageCodes.Template(MessageCodes.ValidationFailed)));
        return new BrandingSettings(appName, primaryColor, radius, font, theme);
    }

    private static string? Normalize(string? value) => value?.Trim() is { Length: > 0 } v ? v : null;

    /// <summary>Echoed values are cut to 40 characters (messages never repeat large input).</summary>
    private static string Clip(string value) => value.Length <= 40 ? value : value[..40] + "…";

    /// <summary>The audit <c>changes</c> of a settings change: <c>[{"m":"primaryColor","o":"#..","n":"#.."}]</c> per changed token.</summary>
    public static string AuditChanges(BrandingSettings before, BrandingSettings after)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartArray();
            Change(w, "appName", before.AppName, after.AppName);
            Change(w, "primaryColor", before.PrimaryColor, after.PrimaryColor);
            Change(w, "radius", before.Radius, after.Radius);
            Change(w, "font", before.Font, after.Font);
            Change(w, "theme", before.Theme, after.Theme);
            w.WriteEndArray();
        }
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>The audit <c>changes</c> of an image change: <c>[{"m":"logoLight","o":"&lt;sha256&gt;","n":"&lt;sha256&gt;"}]</c> (hashes, never bytes).</summary>
    public static string AuditImageChange(string slot, string? beforeSha256, string? afterSha256)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>(160);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartArray();
            Change(w, slot, beforeSha256, afterSha256, always: true);
            w.WriteEndArray();
        }
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void Change(Utf8JsonWriter w, string member, string? before, string? after, bool always = false)
    {
        if (!always && string.Equals(before, after, StringComparison.Ordinal)) return;
        w.WriteStartObject();
        w.WriteString("m", member);
        if (before is null) w.WriteNull("o"); else w.WriteString("o", before);
        if (after is null) w.WriteNull("n"); else w.WriteString("n", after);
        w.WriteEndObject();
    }
}
