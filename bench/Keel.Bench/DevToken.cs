using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Keel.Bench;

/// <summary>
/// HS256 development token with the claims Keel's dev scheme maps (same shape as <c>keel dev-token</c>):
/// sub, tenant_id, preferred_username, roles[], iss = Keel:Auth:DevIssuer, aud = Keel:Auth:Audience.
/// </summary>
internal static class DevToken
{
    public static string Create(string signingKey, string issuer, string audience, Guid user, Guid tenant, string name,
        IReadOnlyList<string> roles, TimeSpan lifetime)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var header = Base64Url("{\"alg\":\"HS256\",\"typ\":\"JWT\"}"u8);
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("sub", user.ToString("D"));
            w.WriteString("tenant_id", tenant.ToString("D"));
            w.WriteString("preferred_username", name);
            w.WriteStartArray("roles");
            foreach (var r in roles) w.WriteStringValue(r);
            w.WriteEndArray();
            w.WriteString("iss", issuer);
            w.WriteString("aud", audience);
            w.WriteNumber("iat", now);
            w.WriteNumber("nbf", now);
            w.WriteNumber("exp", now + (long)lifetime.TotalSeconds);
            w.WriteEndObject();
        }
        var payload = Base64Url(buffer.ToArray());
        var signature = HMACSHA256.HashData(Encoding.UTF8.GetBytes(signingKey), Encoding.ASCII.GetBytes(header + "." + payload));
        return header + "." + payload + "." + Base64Url(signature);
    }

    private static string Base64Url(ReadOnlySpan<byte> bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
