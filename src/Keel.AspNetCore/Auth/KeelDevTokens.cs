using System.Globalization;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Keel.AspNetCore.Auth;

/// <summary>
/// Development/test/benchmark tokens: HS256 JWTs signed with <see cref="KeelAuthOptions.DevSigningKey"/>, issued by
/// <see cref="KeelAuthOptions.DevIssuer"/>, carrying the same claim names the API maps (<c>sub</c>, <c>tenant_id</c>,
/// roles). Command: <c>keel dev-token --user &lt;guid&gt; --tenant &lt;guid&gt; --roles A,B [--name n] [--minutes 60]</c>.
/// </summary>
public static class KeelDevTokens
{
    public const string Usage = "Usage: keel dev-token --user <guid> --tenant <guid> --roles A,B [--name <name>] [--minutes <1..1440>]";

    public static string Create(KeelAuthOptions auth, Guid userId, Guid tenantId, IEnumerable<string> roles, string? name = null,
        TimeSpan? lifetime = null, DateTimeOffset? now = null, IReadOnlyDictionary<string, string>? extraClaims = null)
    {
        if (!auth.DevTokensEnabled) throw new InvalidOperationException("Development tokens are disabled (Keel:Auth:DevSigningKey is not set).");
        var issued = (now ?? DateTimeOffset.UtcNow).UtcDateTime;
        var roleClaim = auth.RoleClaims.FirstOrDefault(c => !c.Contains('.', StringComparison.Ordinal)) ?? "roles";
        var claims = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            [auth.UserIdClaim] = userId.ToString("D"),
            [auth.TenantClaim] = tenantId.ToString("D"),
            [auth.UserNameClaim] = name ?? userId.ToString("D"),
            [roleClaim] = roles.ToList(),
        };
        // Optional profile claims (e.g. locale, zoneinfo); they never replace the identity claims above.
        foreach (var (key, value) in extraClaims ?? new Dictionary<string, string>()) claims.TryAdd(key, value);
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = auth.DevIssuer,
            Audience = auth.Audience,
            IssuedAt = issued,
            NotBefore = issued,
            Expires = issued + (lifetime ?? TimeSpan.FromHours(1)),
            Claims = claims,
            SigningCredentials = new SigningCredentials(KeelAuthentication.SigningKey(auth), SecurityAlgorithms.HmacSha256),
        };
        return new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(descriptor);
    }

    /// <summary>Runs <c>keel dev-token ...</c>. Returns -1 when <paramref name="args"/> is not that command, 0 on success, 1 on failure.</summary>
    public static int Run(string[] args, KeelAuthOptions auth, TextWriter? output = null)
    {
        if (args is not ["keel", "dev-token", ..]) return -1;
        output ??= Console.Out;
        Guid? user = null, tenant = null;
        string? name = null;
        var roles = new List<string>();
        var minutes = 60;
        for (var i = 2; i < args.Length; i++)
        {
            var value = i + 1 < args.Length ? args[i + 1] : null;
            switch (args[i])
            {
                case "--user" when Guid.TryParse(value, out var u): user = u; i++; break;
                case "--tenant" when Guid.TryParse(value, out var t): tenant = t; i++; break;
                case "--roles" when value is not null:
                    roles.AddRange(value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)); i++; break;
                case "--name" when value is { Length: > 0 }: name = value; i++; break;
                case "--minutes" when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var m) && m is > 0 and <= 1440:
                    minutes = m; i++; break;
                default:
                    output.WriteLine(Usage);
                    return 1;
            }
        }
        if (user is null || tenant is null)
        {
            output.WriteLine(Usage);
            return 1;
        }
        if (!auth.DevTokensEnabled)
        {
            output.WriteLine("keel: development tokens are disabled (set Keel:Auth:DevSigningKey).");
            return 1;
        }
        output.WriteLine(Create(auth, user.Value, tenant.Value, roles, name, TimeSpan.FromMinutes(minutes)));
        return 0;
    }
}
