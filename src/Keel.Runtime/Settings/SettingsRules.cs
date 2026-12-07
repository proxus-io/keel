using System.Buffers;
using System.Globalization;
using System.Text.Json;
using Keel.Runtime.I18n;
using Keel.Runtime.Json;

namespace Keel.Runtime.Settings;

/// <summary>One stored layer: values by key and (tenant layer only) the keys users may not override.</summary>
public sealed record SettingsLayer(IReadOnlyDictionary<string, SettingValue> Values, IReadOnlyList<string> Locked)
{
    public static SettingsLayer Empty { get; } = new(new Dictionary<string, SettingValue>(StringComparer.Ordinal), []);

    public bool IsEmpty => Values.Count == 0 && Locked.Count == 0;

    public bool IsLocked(string key) => Locked.Contains(key, StringComparer.Ordinal);
}

/// <summary>Which layer an effective value comes from.</summary>
public enum SettingSource
{
    /// <summary>The descriptor's built-in default (or none: the client decides).</summary>
    Default,
    /// <summary>The host's configuration (<c>Keel:Settings:Defaults:{key}</c>).</summary>
    App,
    /// <summary>The organization default set by an administrator.</summary>
    Tenant,
    /// <summary>The user's own preference.</summary>
    User,
}

/// <summary>The effective value of a setting for one caller.</summary>
public sealed record ResolvedSetting(SettingDescriptor Setting, SettingValue? Value, SettingSource Source, bool Locked);

/// <summary>
/// Parsing, validation and layering of settings. Request bodies are strict (<c>PUT /api/settings/user|tenant</c>): unknown keys, values
/// outside the allow-list, keys not allowed in the layer and — for users — keys the organization locked are 400 with one entry per key.
/// Stored layers are read leniently (a value the current schema no longer allows is ignored, so a removed setting never breaks a page).
/// </summary>
public static class SettingsRules
{
    public const int MaxBodyBytes = 16 * 1024;
    public const int MaxKeys = 200;

    /// <summary>Effective value per setting: a locked organization value wins; otherwise user ?? organization ?? app ?? built-in default.</summary>
    public static IReadOnlyList<ResolvedSetting> Resolve(SettingsSchema schema, IReadOnlyDictionary<string, SettingValue> app,
        SettingsLayer tenant, SettingsLayer? user)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(tenant);
        var result = new List<ResolvedSetting>(schema.Settings.Count);
        foreach (var s in schema.Settings)
        {
            var locked = (s.Scopes & SettingScopes.Tenant) != 0 && tenant.IsLocked(s.Key);
            var t = (s.Scopes & SettingScopes.Tenant) != 0 ? tenant.Values.GetValueOrDefault(s.Key) : null;
            var u = !locked && (s.Scopes & SettingScopes.User) != 0 ? user?.Values.GetValueOrDefault(s.Key) : null;
            var a = app.GetValueOrDefault(s.Key);
            result.Add(u is not null ? new(s, u, SettingSource.User, false)
                : t is not null ? new(s, t, SettingSource.Tenant, locked)
                : a is not null ? new(s, a, SettingSource.App, locked)
                : new(s, s.Default, SettingSource.Default, locked));
        }
        return result;
    }

    /// <summary>
    /// Parses a layer body: <c>{"values":{"key":value|null,..}}</c>, plus <c>"locked":["key",..]</c> for the tenant layer. null values are
    /// "not set". Every invalid entry is reported (400 <see cref="KeelValidationException"/>, field = the key, or <c>locked</c>).
    /// </summary>
    public static SettingsLayer Parse(ReadOnlySpan<byte> json, SettingsSchema schema, SettingScopes layer, SettingsLayer? tenant = null,
        TextSource? text = null)
    {
        ArgumentNullException.ThrowIfNull(schema);
        if (layer is not (SettingScopes.Tenant or SettingScopes.User)) throw new ArgumentOutOfRangeException(nameof(layer));
        text ??= TextSource.Invariant;
        var errors = new Errors(text);
        var values = new Dictionary<string, SettingValue>(StringComparer.Ordinal);
        var locked = new List<string>();
        var reader = new Utf8JsonReader(json, new JsonReaderOptions { MaxDepth = 4 });
        JsonReading.Start(ref reader);
        JsonReading.Expect(ref reader, JsonTokenType.StartObject, "$", "an object");
        bool seenValues = false, seenLocked = false;
        while (true)
        {
            JsonReading.Next(ref reader, "$");
            if (reader.TokenType == JsonTokenType.EndObject) break;
            var name = JsonReading.ReadPropertyName(ref reader, "$");
            if (name == "values" && !seenValues)
            {
                seenValues = true;
                ReadValues(ref reader, schema, layer, tenant, values, errors);
            }
            else if (name == "locked" && layer == SettingScopes.Tenant && !seenLocked)
            {
                seenLocked = true;
                ReadLocked(ref reader, schema, locked, errors);
            }
            else throw new KeelQueryException($"Unknown or duplicate property '{name}'.") { Field = name };
        }
        JsonReading.End(ref reader);
        errors.ThrowIfAny();
        return new SettingsLayer(values, locked);
    }

    private static void ReadValues(ref Utf8JsonReader reader, SettingsSchema schema, SettingScopes layer, SettingsLayer? tenant,
        Dictionary<string, SettingValue> values, Errors errors)
    {
        JsonReading.Next(ref reader, "$.values");
        JsonReading.Expect(ref reader, JsonTokenType.StartObject, "$.values", "an object");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            JsonReading.Next(ref reader, "$.values");
            if (reader.TokenType == JsonTokenType.EndObject) break;
            var key = JsonReading.ReadPropertyName(ref reader, "$.values");
            if (!seen.Add(key)) throw new KeelQueryException($"Duplicate setting '{Clip(key)}'.") { Field = Clip(key) };
            if (seen.Count > MaxKeys) throw new KeelQueryException($"At most {MaxKeys} settings per request.");
            JsonReading.Next(ref reader, "$.values." + key);
            var setting = schema.Find(key);
            if (setting is null)
            {
                reader.Skip();
                errors.Fail(Clip(key), MessageCodes.SettingsUnknown);
                continue;
            }
            if (reader.TokenType == JsonTokenType.Null) continue;
            if ((setting.Scopes & layer) == 0)
            {
                reader.Skip();
                errors.Fail(key, MessageCodes.SettingsScope);
                continue;
            }
            if (layer == SettingScopes.User && tenant is not null && (setting.Scopes & SettingScopes.Tenant) != 0 && tenant.IsLocked(key))
            {
                reader.Skip();
                errors.Fail(key, MessageCodes.SettingsLocked);
                continue;
            }
            var value = ReadValue(ref reader, setting);
            if (value is not null && SettingsSchema.IsValid(setting, value)) values[key] = value;
            else if (setting.Kind == SettingKind.Int)
                errors.Fail(key, MessageCodes.SettingsRange, ("min", Num(setting.Min)), ("max", Num(setting.Max)));
            else errors.Fail(key, MessageCodes.SettingsChoice, ("value", Clip(value?.ToString() ?? "?")));
        }
    }

    private static void ReadLocked(ref Utf8JsonReader reader, SettingsSchema schema, List<string> locked, Errors errors)
    {
        JsonReading.Next(ref reader, "$.locked");
        JsonReading.Expect(ref reader, JsonTokenType.StartArray, "$.locked", "an array");
        while (true)
        {
            JsonReading.Next(ref reader, "$.locked");
            if (reader.TokenType == JsonTokenType.EndArray) break;
            if (reader.TokenType != JsonTokenType.String) throw new KeelQueryException("'locked' must be an array of setting keys.") { Field = "locked" };
            var key = JsonReading.ReadString(ref reader, "$.locked");
            if (locked.Count >= MaxKeys) throw new KeelQueryException($"At most {MaxKeys} settings per request.");
            var setting = schema.Find(key);
            if (setting is null) errors.Fail(Clip(key), MessageCodes.SettingsUnknown);
            else if ((setting.Scopes & SettingScopes.Tenant) == 0) errors.Fail(key, MessageCodes.SettingsScope);
            else if (!locked.Contains(key, StringComparer.Ordinal)) locked.Add(key);
        }
    }

    /// <summary>Reads the current token as a value of the setting's kind (null for a mismatched JSON type; the caller reports it).</summary>
    private static SettingValue? ReadValue(ref Utf8JsonReader reader, SettingDescriptor setting)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.String when setting.Kind is SettingKind.Choice or SettingKind.Token or SettingKind.TimeZone or SettingKind.Locale:
                return SettingValue.OfText(setting.Kind, Bounded(reader.GetString()));
            case JsonTokenType.String:
                return SettingValue.Token(reader.GetString() ?? "");
            case JsonTokenType.Number when setting.Kind is SettingKind.Int:
                return reader.TryGetInt64(out var n) ? SettingValue.Int(n) : SettingValue.Int(long.MinValue);
            case JsonTokenType.True or JsonTokenType.False when setting.Kind is SettingKind.Bool:
                return SettingValue.Bool(reader.TokenType == JsonTokenType.True);
            default:
                reader.Skip();
                return null;
        }
    }

    // ------------------------------------------------------------------ storage

    /// <summary>Stored values (<c>{"key":value}</c>) as JSON for the jsonb column; only valid entries are ever written.</summary>
    public static string ValuesJson(IReadOnlyDictionary<string, SettingValue> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            foreach (var (key, value) in values.OrderBy(v => v.Key, StringComparer.Ordinal))
            {
                w.WritePropertyName(key);
                value.WriteTo(w);
            }
            w.WriteEndObject();
        }
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>The locked keys as a JSON array for the jsonb column.</summary>
    public static string LockedJson(IReadOnlyList<string> locked)
    {
        ArgumentNullException.ThrowIfNull(locked);
        var buffer = new ArrayBufferWriter<byte>(64);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartArray();
            foreach (var key in locked.Order(StringComparer.Ordinal)) w.WriteStringValue(key);
            w.WriteEndArray();
        }
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>Reads a stored layer leniently: unknown keys and values the schema no longer allows are dropped.</summary>
    public static SettingsLayer ReadStored(SettingsSchema schema, string? valuesJson, string? lockedJson)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var values = new Dictionary<string, SettingValue>(StringComparer.Ordinal);
        var locked = new List<string>();
        if (!string.IsNullOrEmpty(valuesJson))
        {
            using var doc = JsonDocument.Parse(valuesJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
                foreach (var p in doc.RootElement.EnumerateObject())
                {
                    if (schema.Find(p.Name) is not { } s) continue;
                    SettingValue? v = (p.Value.ValueKind, s.Kind) switch
                    {
                        (JsonValueKind.String, SettingKind.Choice or SettingKind.Token or SettingKind.TimeZone or SettingKind.Locale)
                            => SettingValue.OfText(s.Kind, Bounded(p.Value.GetString())),
                        (JsonValueKind.Number, SettingKind.Int) when p.Value.TryGetInt64(out var n) => SettingValue.Int(n),
                        (JsonValueKind.True or JsonValueKind.False, SettingKind.Bool) => SettingValue.Bool(p.Value.GetBoolean()),
                        _ => null,
                    };
                    if (v is not null && SettingsSchema.IsValid(s, v)) values[p.Name] = v;
                }
        }
        if (!string.IsNullOrEmpty(lockedJson))
        {
            using var doc = JsonDocument.Parse(lockedJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
                foreach (var e in doc.RootElement.EnumerateArray())
                    if (e.ValueKind == JsonValueKind.String && schema.Find(e.GetString()!) is { } s && (s.Scopes & SettingScopes.Tenant) != 0
                        && !locked.Contains(s.Key, StringComparer.Ordinal))
                        locked.Add(s.Key);
        }
        return new SettingsLayer(values, locked);
    }

    /// <summary>The audit <c>changes</c> of an organization-default change: <c>[{"m":"ui.viewStrategy","o":"single","n":"tabs"}]</c>, locks
    /// as <c>{"m":"locked:ui.viewStrategy","o":"false","n":"true"}</c>.</summary>
    public static string AuditChanges(SettingsLayer before, SettingsLayer after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartArray();
            foreach (var key in before.Values.Keys.Union(after.Values.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal))
            {
                var o = before.Values.GetValueOrDefault(key)?.ToString();
                var n = after.Values.GetValueOrDefault(key)?.ToString();
                if (!string.Equals(o, n, StringComparison.Ordinal)) Change(w, key, o, n);
            }
            foreach (var key in before.Locked.Union(after.Locked, StringComparer.Ordinal).Order(StringComparer.Ordinal))
            {
                bool o = before.IsLocked(key), n = after.IsLocked(key);
                if (o != n) Change(w, "locked:" + key, o ? "true" : "false", n ? "true" : "false");
            }
            w.WriteEndArray();
        }
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void Change(Utf8JsonWriter w, string member, string? before, string? after)
    {
        w.WriteStartObject();
        w.WriteString("m", member);
        if (before is null) w.WriteNull("o"); else w.WriteString("o", before);
        if (after is null) w.WriteNull("n"); else w.WriteString("n", after);
        w.WriteEndObject();
    }

    /// <summary>String values are short tokens: anything over 128 characters is cut before normalization (and then fails validation).</summary>
    private static string Bounded(string? value) => value is null ? "" : value.Length <= 128 ? value : value[..128];

    private static string Num(long value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>Echoed keys and values are cut to 40 characters (messages never repeat large input).</summary>
    private static string Clip(string value) => value.Length <= 40 ? value : value[..40] + "…";

    /// <summary>Per-key errors, reported together (400 <see cref="KeelValidationException"/>).</summary>
    private sealed class Errors(TextSource text)
    {
        private readonly Dictionary<string, string[]> _errors = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string[]> _codes = new(StringComparer.Ordinal);

        public void Fail(string field, string code, params ReadOnlySpan<(string Name, string Value)> args)
        {
            _errors[field] = [text.Message(code, MessageCodes.Template(code), args)];
            _codes[field] = [code];
        }

        public void ThrowIfAny()
        {
            if (_errors.Count > 0)
                throw new KeelValidationException(_errors, _codes, text.Message(MessageCodes.ValidationFailed, MessageCodes.Template(MessageCodes.ValidationFailed)));
        }
    }
}
