using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Keel.Security;

namespace Keel.AspNetCore.Auth;

/// <summary>
/// Maps a validated token's claims to <see cref="CurrentUser"/>: user id (<see cref="KeelAuthOptions.UserIdClaim"/>, a GUID),
/// tenant (<see cref="KeelAuthOptions.TenantClaim"/>, a GUID), name and roles (<see cref="KeelAuthOptions.RoleClaims"/>:
/// plain multi-valued claims or a path into a JSON object claim such as Keycloak's <c>realm_access.roles</c>).
/// Role names are de-duplicated and bounded; unknown roles are later ignored by the security engine (they grant nothing).
/// </summary>
public static class KeelClaims
{
    public const int MaxRoles = 64;
    public const int MaxRoleLength = 128;

    public static bool TryGetUser(ClaimsPrincipal principal, KeelAuthOptions options, out CurrentUser user)
    {
        user = null!;
        if (principal.Identity?.IsAuthenticated != true) return false;
        if (!TryGuid(principal.FindFirst(options.UserIdClaim)?.Value, out var userId)) return false;
        if (!TryGuid(principal.FindFirst(options.TenantClaim)?.Value, out var tenantId)) return false;
        var name = principal.FindFirst(options.UserNameClaim)?.Value is { Length: > 0 and <= 256 } n ? n : userId.ToString("D");
        user = new CurrentUser(userId, tenantId, name, Roles(principal, options));
        return true;
    }

    public static IReadOnlyList<string> Roles(ClaimsPrincipal principal, KeelAuthOptions options)
    {
        var roles = new List<string>();
        foreach (var source in options.RoleClaims)
        {
            var dot = source.IndexOf('.', StringComparison.Ordinal);
            if (dot < 0)
            {
                foreach (var claim in principal.FindAll(source))
                {
                    if (claim.ValueType == "JSON_ARRAY" || claim.Value.StartsWith('[')) AddJsonArray(claim.Value, roles);
                    else Add(claim.Value, roles);
                }
                continue;
            }
            foreach (var claim in principal.FindAll(source[..dot]))
                AddFromJsonPath(claim.Value, source[(dot + 1)..], roles);
        }
        return roles;
    }

    private static void AddFromJsonPath(string json, string path, List<string> roles)
    {
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
            var element = document.RootElement;
            foreach (var segment in path.Split('.'))
            {
                if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(segment, out element)) return;
            }
            if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in element.EnumerateArray())
                    if (item.ValueKind == JsonValueKind.String) Add(item.GetString()!, roles);
            }
            else if (element.ValueKind == JsonValueKind.String)
            {
                Add(element.GetString()!, roles);
            }
        }
        catch (JsonException)
        {
            // not JSON: no roles from this source
        }
    }

    private static void AddJsonArray(string json, List<string> roles)
    {
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(json));
        try
        {
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray) return;
            while (reader.Read() && reader.TokenType == JsonTokenType.String) Add(reader.GetString()!, roles);
        }
        catch (JsonException)
        {
            // not a JSON array: ignore
        }
    }

    private static void Add(string role, List<string> roles)
    {
        if (role.Length is 0 or > MaxRoleLength || roles.Count >= MaxRoles || roles.Contains(role, StringComparer.Ordinal)) return;
        roles.Add(role);
    }

    private static bool TryGuid(string? value, out Guid result)
    {
        result = Guid.Empty;
        return value is { Length: > 0 and <= 64 } && Guid.TryParse(value, out result) && result != Guid.Empty;
    }
}
