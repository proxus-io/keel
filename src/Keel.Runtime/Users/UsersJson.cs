using System.Text.Json;
using Keel.Runtime.I18n;
using Keel.Runtime.Json;

namespace Keel.Runtime.Users;

/// <summary>A parsed <c>PATCH /api/tenants/{id}</c> body: only the present members change.</summary>
public sealed record TenantPatch(bool HasDisplayName, string? DisplayName, bool? Suspended, string? Reason);

/// <summary>
/// Strict readers of the user and tenant administration bodies (unknown or duplicate properties are 400) and the normalization of the
/// identity facts taken from a validated token (display name, email).
/// </summary>
public static class UsersJson
{
    public const int MaxBodyBytes = 16 * 1024;
    public const int MaxReasonLength = 500;
    public const int MaxDisplayNameLength = 200;
    public const int MaxEmailLength = 254;
    public const int MaxTenantNameLength = 100;

    /// <summary><c>{"roles":["A","B"],"reason"?:"..."}</c> (role names 1..128 characters, at most 64).</summary>
    public static (IReadOnlyList<string> Roles, string? Reason) ParseRoles(ReadOnlySpan<byte> json)
    {
        var reader = Begin(json);
        List<string>? roles = null;
        string? reason = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (NextProperty(ref reader, seen, out var name))
        {
            switch (name)
            {
                case "roles":
                    JsonReading.Expect(ref reader, JsonTokenType.StartArray, "$.roles", "an array of role names");
                    roles = [];
                    while (true)
                    {
                        JsonReading.Next(ref reader, "$.roles");
                        if (reader.TokenType == JsonTokenType.EndArray) break;
                        var role = JsonReading.ReadString(ref reader, "$.roles");
                        if (role.Length is 0 or > UserRoleRules.MaxRoleLength || role.Any(char.IsControl))
                            throw new KeelQueryException("Invalid role name.") { Field = "roles" };
                        if (roles.Count >= UserRoleRules.MaxRoles) throw new KeelQueryException($"At most {UserRoleRules.MaxRoles} roles.") { Field = "roles" };
                        roles.Add(role);
                    }
                    break;
                case "reason":
                    reason = ReadReason(ref reader);
                    break;
                default:
                    throw Unknown(name);
            }
        }
        JsonReading.End(ref reader);
        return (roles ?? throw new KeelQueryException("'roles' is required.") { Field = "roles" }, reason);
    }

    /// <summary><c>{"reason"?:"..."}</c> or an empty body (activate / deactivate).</summary>
    public static string? ParseReason(ReadOnlySpan<byte> json)
    {
        if (json.IsEmpty || json.Trim(" \t\r\n"u8).IsEmpty) return null;
        var reader = Begin(json);
        string? reason = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (NextProperty(ref reader, seen, out var name))
        {
            if (name != "reason") throw Unknown(name);
            reason = ReadReason(ref reader);
        }
        JsonReading.End(ref reader);
        return reason;
    }

    /// <summary><c>{"displayName"?:string|null,"suspended"?:bool,"reason"?:string}</c>; the display name is validated (400).</summary>
    public static TenantPatch ParseTenantPatch(ReadOnlySpan<byte> json, TextSource? text = null)
    {
        var reader = Begin(json);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        bool hasName = false;
        string? displayName = null, reason = null;
        bool? suspended = null;
        while (NextProperty(ref reader, seen, out var name))
        {
            switch (name)
            {
                case "displayName":
                    hasName = true;
                    displayName = reader.TokenType == JsonTokenType.Null ? null : JsonReading.ReadString(ref reader, "$.displayName").Trim();
                    if (displayName is { Length: 0 }) displayName = null;
                    if (displayName is not null && (displayName.Length > MaxTenantNameLength || displayName.Any(char.IsControl)))
                    {
                        text ??= TextSource.Invariant;
                        var message = text.Message(UserMessageCodes.TenantName, MessageCodes.Template(UserMessageCodes.TenantName),
                            ("max", MaxTenantNameLength.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                        throw new KeelValidationException(
                            new Dictionary<string, string[]>(StringComparer.Ordinal) { ["displayName"] = [message] },
                            new Dictionary<string, string[]>(StringComparer.Ordinal) { ["displayName"] = [UserMessageCodes.TenantName] });
                    }
                    break;
                case "suspended":
                    suspended = reader.TokenType switch
                    {
                        JsonTokenType.True => true,
                        JsonTokenType.False => false,
                        _ => throw new KeelQueryException("'suspended' must be a boolean.") { Field = "suspended" },
                    };
                    break;
                case "reason":
                    reason = ReadReason(ref reader);
                    break;
                default:
                    throw Unknown(name);
            }
        }
        JsonReading.End(ref reader);
        return new TenantPatch(hasName, displayName, suspended, reason);
    }

    /// <summary>A reason: control characters removed, trimmed, empty ⇒ null, over <see cref="MaxReasonLength"/> ⇒ 400.</summary>
    public static string? NormalizeReason(string? value)
    {
        if (value is null) return null;
        var text = new string([.. value.Where(c => !char.IsControl(c))]).Trim();
        if (text.Length > MaxReasonLength) throw new KeelQueryException($"The reason exceeds {MaxReasonLength} characters.") { Field = "reason" };
        return text.Length == 0 ? null : text;
    }

    /// <summary>The display name from a token: control characters removed, trimmed, at most 200 characters; null when empty.</summary>
    public static string? DisplayName(string? value)
    {
        if (value is null || !Text.KeelText.IsStorable(value)) return null;
        var text = new string([.. value.Where(c => !char.IsControl(c))]).Trim();
        if (text.Length > MaxDisplayNameLength) text = text[..MaxDisplayNameLength].TrimEnd();
        return text.Length == 0 ? null : text;
    }

    /// <summary>An email from a token when it is plausible (one <c>@</c> with text on both sides, no spaces or control characters, at most
    /// 254 characters); otherwise null (never stored).</summary>
    public static string? Email(string? value)
    {
        if (value is null) return null;
        var text = value.Trim();
        if (text.Length is < 3 or > MaxEmailLength || !Text.KeelText.IsStorable(text)) return null;
        var at = text.IndexOf('@', StringComparison.Ordinal);
        if (at <= 0 || at == text.Length - 1 || text.IndexOf('@', at + 1) >= 0) return null;
        foreach (var c in text)
            if (char.IsWhiteSpace(c) || char.IsControl(c) || c is '<' or '>' or '"') return null;
        return text;
    }

    /// <summary>A stored role array (<c>["A","B"]</c>; non-strings and anything malformed are skipped: stored data never fails a request).</summary>
    public static IReadOnlyList<string> ReadRoleArray(string? json)
    {
        if (string.IsNullOrEmpty(json)) return [];
        var roles = new List<string>();
        try
        {
            var reader = new Utf8JsonReader(System.Text.Encoding.UTF8.GetBytes(json));
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray) return [];
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                if (reader.TokenType == JsonTokenType.String && reader.GetString() is { Length: > 0 and <= UserRoleRules.MaxRoleLength } r
                    && roles.Count < UserRoleRules.MaxRoles && !roles.Contains(r, StringComparer.Ordinal))
                    roles.Add(r);
        }
        catch (JsonException)
        {
            // keep what was read
        }
        return roles;
    }

    /// <summary>A role array as stored (<c>["A","B"]</c>), at most <see cref="UserRoleRules.MaxRoles"/> entries.</summary>
    public static string WriteRoleArray(IEnumerable<string> roles)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>(128);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartArray();
            foreach (var r in roles.Take(UserRoleRules.MaxRoles)) w.WriteStringValue(r);
            w.WriteEndArray();
        }
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>A JSON array of GUIDs (<c>["…","…"]</c>) for set-membership parameters.</summary>
    public static string WriteGuidArray(IEnumerable<Guid> ids)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>(128);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartArray();
            foreach (var id in ids) w.WriteStringValue(id);
            w.WriteEndArray();
        }
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static Utf8JsonReader Begin(ReadOnlySpan<byte> json)
    {
        var reader = new Utf8JsonReader(json, new JsonReaderOptions { MaxDepth = 4 });
        JsonReading.Start(ref reader);
        JsonReading.Expect(ref reader, JsonTokenType.StartObject, "$", "an object");
        return reader;
    }

    /// <summary>Moves to the next property's value; false at the end of the object. Duplicates are 400.</summary>
    private static bool NextProperty(ref Utf8JsonReader reader, HashSet<string> seen, out string name)
    {
        JsonReading.Next(ref reader, "$");
        if (reader.TokenType == JsonTokenType.EndObject)
        {
            name = "";
            return false;
        }
        name = JsonReading.ReadPropertyName(ref reader, "$");
        if (!seen.Add(name)) throw new KeelQueryException($"Duplicate property '{name}'.") { Field = name };
        JsonReading.Next(ref reader, "$." + name);
        return true;
    }

    private static string? ReadReason(ref Utf8JsonReader reader) => reader.TokenType == JsonTokenType.Null
        ? null
        : NormalizeReason(JsonReading.ReadString(ref reader, "$.reason"));

    private static KeelQueryException Unknown(string name) => new($"Unknown property '{name}'.") { Field = name };
}
