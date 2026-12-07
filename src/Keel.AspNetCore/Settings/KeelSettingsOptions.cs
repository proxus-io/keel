using Keel.Runtime.Settings;
using Microsoft.Extensions.Configuration;

namespace Keel.AspNetCore.Settings;

/// <summary>
/// Layered application settings (<c>Keel:Settings:*</c>): <c>Enabled</c> (true; false ⇒ <c>/api/settings</c> is 404 and meta announces
/// nothing, so the UI keeps its choices on the device) and <c>Defaults:{key}</c> — the application default of a setting, e.g.
/// <c>Keel:Settings:Defaults:ui.viewStrategy=tabs</c> (an invalid value or an unknown key fails at startup). Modules and hosts add
/// settings with <see cref="Register"/>; the built-ins are <see cref="BuiltInSettings"/>.
/// </summary>
public sealed class KeelSettingsOptions
{
    private readonly List<SettingDescriptor> _registered = [];
    private readonly Dictionary<string, string> _defaults = new(StringComparer.Ordinal);
    private Built? _built;

    public bool Enabled { get; set; } = true;

    /// <summary>Dashboard ids offered by the <c>ui.startPage</c> setting (set by the runtime from the model; none = no such setting).</summary>
    public IReadOnlyList<string> StartPages
    {
        get;
        set
        {
            if (field.SequenceEqual(value, StringComparer.Ordinal)) return;
            field = value;
            _built = null;
        }
    } = [];

    /// <summary>Does <c>ui.startPage</c> also accept runtime dashboards (set by the runtime from <c>Keel:Dashboards:Enabled</c>)?</summary>
    public bool RuntimeStartPages
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            _built = null;
        }
    }

    /// <summary>Adds an application setting (shown on the settings page in its <see cref="SettingDescriptor.Group"/>).</summary>
    public KeelSettingsOptions Register(SettingDescriptor setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        _registered.Add(setting);
        _built = null;
        return this;
    }

    /// <summary>Sets the application default of <paramref name="key"/> (the invariant text form: a choice, token, number or true / false).</summary>
    public KeelSettingsOptions SetDefault(string key, string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(value);
        _defaults[key] = value;
        _built = null;
        return this;
    }

    public KeelSettingsOptions ReadFrom(IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(section);
        if (section["Enabled"] is { Length: > 0 } enabled) Enabled = bool.Parse(enabled);
        foreach (var child in section.GetSection("Defaults").GetChildren())
            if (child.Value is { } value) SetDefault(child.Key, value);
        return this;
    }

    /// <summary>The schema (built-ins for <paramref name="locales"/> plus registered settings) and the validated application defaults.</summary>
    public (SettingsSchema Schema, IReadOnlyDictionary<string, SettingValue> App) Build(IReadOnlyList<string> locales)
    {
        ArgumentNullException.ThrowIfNull(locales);
        if (_built is { } b && b.Locales.SequenceEqual(locales, StringComparer.Ordinal)) return (b.Schema, b.App);
        var schema = SettingsSchema.Create([.. BuiltInSettings.Create(locales, StartPages, RuntimeStartPages), .. _registered]);
        var app = new Dictionary<string, SettingValue>(StringComparer.Ordinal);
        foreach (var (key, text) in _defaults)
        {
            var setting = schema.Find(key) ?? throw new InvalidOperationException($"Keel:Settings:Defaults:{key}: unknown setting.");
            app[key] = SettingsSchema.ParseText(setting, text)
                ?? throw new InvalidOperationException($"Keel:Settings:Defaults:{key}: '{text}' is not an allowed value.");
        }
        _built = new Built(locales, schema, app);
        return (schema, app);
    }

    /// <summary>The built schema (a reference, so concurrent readers see a complete value).</summary>
    private sealed record Built(IReadOnlyList<string> Locales, SettingsSchema Schema, IReadOnlyDictionary<string, SettingValue> App);
}
