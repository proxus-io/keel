using System.Buffers;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;

namespace Keel.AspNetCore.Auth;

/// <summary>What a view-as token grants: read-only access as <see cref="Roles"/> (and optionally <see cref="UserId"/> as
/// <c>currentUserId</c>), for the administrator <see cref="Admin"/> of <see cref="Tenant"/>, until <see cref="ExpiresAt"/>.</summary>
public sealed record ViewAsClaims(Guid Tenant, Guid Admin, IReadOnlyList<string> Roles, Guid? UserId, string? UserName,
    DateTimeOffset ExpiresAt, Guid Id);

/// <summary>
/// View-as tokens: <c>base64url(payload) "." base64url(HMAC-SHA256(key, payload))</c> with the payload
/// <c>{"v":1,"t":tenant,"a":admin,"r":[roles],"u":user?,"n":name?,"e":unixSeconds,"j":id}</c>. Written and read with
/// <see cref="Utf8JsonWriter"/> / <see cref="Utf8JsonReader"/> (no serializer); the MAC is compared in constant time before the payload is
/// parsed. <see cref="TryRead"/> checks integrity and shape only: the caller checks expiry, tenant, admin and that the admin is still
/// administrative.
/// </summary>
public static class ViewAsToken
{
    public const int MaxLength = 4096;
    public const int MaxRoles = 32;
    public const int MaxRoleLength = 128;
    public const int MaxUserNameLength = 200;

    public static string Create(byte[] key, ViewAsClaims claims)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(claims);
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteNumber("v", 1);
            w.WriteString("t", claims.Tenant);
            w.WriteString("a", claims.Admin);
            w.WriteStartArray("r");
            foreach (var role in claims.Roles) w.WriteStringValue(role);
            w.WriteEndArray();
            if (claims.UserId is { } user) w.WriteString("u", user);
            if (claims.UserName is { } name) w.WriteString("n", name);
            w.WriteNumber("e", claims.ExpiresAt.ToUnixTimeSeconds());
            w.WriteString("j", claims.Id);
            w.WriteEndObject();
        }
        var payload = buffer.WrittenSpan;
        return Base64Url.EncodeToString(payload) + "." + Base64Url.EncodeToString(HMACSHA256.HashData(key, payload));
    }

    /// <summary>Verifies the MAC (constant time) and parses the payload; false for anything malformed or tampered.</summary>
    public static bool TryRead(byte[] key, string? token, out ViewAsClaims claims)
    {
        ArgumentNullException.ThrowIfNull(key);
        claims = null!;
        if (token is not { Length: > 0 and <= MaxLength }) return false;
        var dot = token.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0 || dot != token.LastIndexOf('.')) return false;
        byte[] payload, mac;
        try
        {
            payload = Base64Url.DecodeFromChars(token.AsSpan(0, dot));
            mac = Base64Url.DecodeFromChars(token.AsSpan(dot + 1));
        }
        catch (FormatException)
        {
            return false;
        }
        if (!CryptographicOperations.FixedTimeEquals(HMACSHA256.HashData(key, payload), mac)) return false;
        try
        {
            return Parse(payload, out claims);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool Parse(ReadOnlySpan<byte> payload, out ViewAsClaims claims)
    {
        claims = null!;
        var reader = new Utf8JsonReader(payload, new JsonReaderOptions { MaxDepth = 4 });
        int? version = null;
        Guid? tenant = null, admin = null, user = null, id = null;
        string? name = null;
        long? expires = null;
        List<string>? roles = null;
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return false;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var property = reader.GetString();
            reader.Read();
            switch (property)
            {
                case "v" when reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var v): version = v; break;
                case "t" when reader.TokenType == JsonTokenType.String && reader.TryGetGuid(out var t): tenant = t; break;
                case "a" when reader.TokenType == JsonTokenType.String && reader.TryGetGuid(out var a): admin = a; break;
                case "u" when reader.TokenType == JsonTokenType.String && reader.TryGetGuid(out var u): user = u; break;
                case "j" when reader.TokenType == JsonTokenType.String && reader.TryGetGuid(out var j): id = j; break;
                case "n" when reader.TokenType == JsonTokenType.String: name = reader.GetString(); break;
                case "e" when reader.TokenType == JsonTokenType.Number && reader.TryGetInt64(out var e): expires = e; break;
                case "r" when reader.TokenType == JsonTokenType.StartArray:
                    roles = [];
                    while (reader.Read() && reader.TokenType == JsonTokenType.String)
                    {
                        if (roles.Count == MaxRoles) return false;
                        roles.Add(reader.GetString()!);
                    }
                    if (reader.TokenType != JsonTokenType.EndArray) return false;
                    break;
                default:
                    return false;
            }
        }
        if (reader.TokenType != JsonTokenType.EndObject || version != 1 || tenant is null || admin is null || id is null || expires is null
            || roles is null or { Count: 0 } || expires < 0 || expires > 253402300799)
            return false;
        claims = new ViewAsClaims(tenant.Value, admin.Value, roles, user, name, DateTimeOffset.FromUnixTimeSeconds(expires.Value), id.Value);
        return true;
    }
}
