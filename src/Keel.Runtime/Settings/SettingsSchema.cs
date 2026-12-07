using System.Globalization;

namespace Keel.Runtime.Settings;

/// <summary>
/// The allow-list of settings (built-in plus registered ones). Keys are <c>[a-z][a-zA-Z0-9]*</c> segments joined by dots (at least two,
/// at most 64 characters); choices are tokens; int ranges are bounded; defaults must be valid. A broken registration fails at startup.
/// </summary>
public sealed class SettingsSchema
{
    public const int MaxKeyLength = 64;
    public const int MaxTokenLength = 40;
    private readonly Dictionary<string, SettingDescriptor> _byKey;

    private SettingsSchema(IReadOnlyList<SettingDescriptor> settings)
    {
        Settings = settings;
        _byKey = settings.ToDictionary(s => s.Key, StringComparer.Ordinal);
    }

    /// <summary>Every setting, in registration order (built-ins first).</summary>
    public IReadOnlyList<SettingDescriptor> Settings { get; }

    public SettingDescriptor? Find(string key) => _byKey.GetValueOrDefault(key);

    /// <summary>Validates and freezes <paramref name="settings"/>; throws <see cref="InvalidOperationException"/> for a broken descriptor.</summary>
    public static SettingsSchema Create(IEnumerable<SettingDescriptor> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var list = new List<SettingDescriptor>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var s in settings)
        {
            if (!IsKey(s.Key)) throw new InvalidOperationException($"Setting key '{s.Key}' must be dot-separated identifiers ('area.name').");
            if (!keys.Add(s.Key)) throw new InvalidOperationException($"Setting '{s.Key}' is registered twice.");
            if (s.Scopes == SettingScopes.None) throw new InvalidOperationException($"Setting '{s.Key}' allows no layer (tenant and / or user).");
            if (string.IsNullOrWhiteSpace(s.Caption)) throw new InvalidOperationException($"Setting '{s.Key}' needs a caption.");
            if (!IsToken(s.Group)) throw new InvalidOperationException($"Setting '{s.Key}' has an invalid group '{s.Group}'.");
            switch (s.Kind)
            {
                case SettingKind.Choice:
                    if (s.Choices.Count == 0 || s.Choices.Any(c => !IsChoice(c)) || s.Choices.Distinct(StringComparer.Ordinal).Count() != s.Choices.Count)
                        throw new InvalidOperationException($"Setting '{s.Key}' needs distinct choice tokens.");
                    break;
                case SettingKind.Int:
                    if (s.Min > s.Max) throw new InvalidOperationException($"Setting '{s.Key}' has Min > Max.");
                    break;
            }
            if (s.Default is { } d && (d.Kind != s.Kind || !IsValid(s, d)))
                throw new InvalidOperationException($"The default of setting '{s.Key}' is not one of its allowed values.");
            list.Add(s);
        }
        return new SettingsSchema(list);
    }

    /// <summary>Is <paramref name="value"/> allowed for <paramref name="setting"/>?</summary>
    public static bool IsValid(SettingDescriptor setting, SettingValue value)
    {
        ArgumentNullException.ThrowIfNull(setting);
        ArgumentNullException.ThrowIfNull(value);
        if (value.Kind != setting.Kind) return false;
        return setting.Kind switch
        {
            SettingKind.Choice => value.Text is { } c && (setting.Choices.Contains(c, StringComparer.Ordinal)
                || (setting.AcceptsRuntimeDashboards && BuiltInSettings.IsRuntimeStartPageChoice(c, out _))),
            SettingKind.Token => IsToken(value.Text),
            SettingKind.TimeZone => value.Text is { } z && Time.KeelTimeZones.Normalize(z) == z,
            SettingKind.Locale => value.Text is { } l && LocaleTag.Normalize(l) == l,
            SettingKind.Int => value.Number >= setting.Min && value.Number <= setting.Max,
            _ => true,
        };
    }

    /// <summary>Parses a configuration string (<c>Keel:Settings:Defaults:{key}</c>) into a valid value of <paramref name="setting"/>, or null.</summary>
    public static SettingValue? ParseText(SettingDescriptor setting, string? text)
    {
        ArgumentNullException.ThrowIfNull(setting);
        text = text?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        SettingValue? value = setting.Kind switch
        {
            SettingKind.Choice or SettingKind.Token or SettingKind.TimeZone or SettingKind.Locale => SettingValue.OfText(setting.Kind, text),
            SettingKind.Int => long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) ? SettingValue.Int(n) : null,
            _ => bool.TryParse(text, out var b) ? SettingValue.Bool(b) : null,
        };
        return value is not null && IsValid(setting, value) ? value : null;
    }

    public static bool IsKey(string? key)
    {
        if (key is not { Length: > 2 and <= MaxKeyLength }) return false;
        var segments = key.Split('.');
        if (segments.Length < 2) return false;
        foreach (var s in segments)
        {
            if (s.Length == 0 || s[0] is < 'a' or > 'z') return false;
            foreach (var c in s)
                if (c is not ((>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9'))) return false;
        }
        return true;
    }

    /// <summary>Lowercase identifier token <c>[a-z][a-z0-9-]{0,39}</c>.</summary>
    public static bool IsToken(string? value)
    {
        if (value is not { Length: > 0 and <= MaxTokenLength } || value[0] is < 'a' or > 'z') return false;
        foreach (var c in value)
            if (c is not ((>= 'a' and <= 'z') or (>= '0' and <= '9') or '-')) return false;
        return true;
    }

    /// <summary>A choice token: like <see cref="IsToken"/> but case-sensitive letters allowed (e.g. locale <c>pt-BR</c>).</summary>
    private static bool IsChoice(string? value)
    {
        if (value is not { Length: > 0 and <= MaxTokenLength } || !char.IsAsciiLetter(value[0])) return false;
        foreach (var c in value)
            if (!char.IsAsciiLetterOrDigit(c) && c != '-') return false;
        return true;
    }
}
