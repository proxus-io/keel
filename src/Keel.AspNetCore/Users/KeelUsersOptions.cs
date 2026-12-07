using Keel.Runtime.Security;
using Keel.Runtime.Users;
using Microsoft.Extensions.Configuration;

namespace Keel.AspNetCore.Users;

/// <summary>
/// The user directory, database role assignment and the operator view (<c>Keel:Users:*</c>):
/// <list type="bullet">
/// <item><c>Enabled</c> (true): callers are recorded in <c>keel.users</c> (from the validated token only), deactivated users and suspended
/// tenants are refused (403), and <c>/api/me</c>, <c>/api/users*</c>, <c>/api/tenants*</c> are served; false ⇒ none of it (404).</item>
/// <item><c>RoleSource</c> = <c>token</c> (default: the token's roles, as before) | <c>database</c> (assigned roles only) | <c>union</c>.</item>
/// <item><c>OperatorRole</c>: the token role (never a database role, never a code-defined role) of system operators, who may list, rename
/// and suspend tenants; unset ⇒ the operator endpoints are 404.</item>
/// <item><c>EmailClaim</c> (<c>email</c>): the claim recorded as the user's email (shown to user administrators only).</item>
/// <item><c>CacheSeconds</c> (15, 0..300): how long a node trusts its cached status and roles of a user (changes made on the node apply at
/// once; other nodes pick them up within this time). <c>TouchSeconds</c> (300, 30..86400): how often last seen is written per user.</item>
/// </list>
/// </summary>
public sealed class KeelUsersOptions
{
    public bool Enabled { get; set; } = true;
    public RoleSource RoleSource { get; set; } = RoleSource.Token;
    public string? OperatorRole { get; set; }
    public string EmailClaim { get; set; } = "email";
    public TimeSpan CacheDuration { get; set; } = TimeSpan.FromSeconds(15);
    public TimeSpan TouchInterval { get; set; } = TimeSpan.FromMinutes(5);

    public KeelUsersOptions ReadFrom(IConfiguration section)
    {
        ArgumentNullException.ThrowIfNull(section);
        if (section["Enabled"] is { Length: > 0 } enabled) Enabled = bool.Parse(enabled);
        if (section["RoleSource"] is { Length: > 0 } source)
            RoleSource = source.ToLowerInvariant() switch
            {
                "token" => RoleSource.Token,
                "database" => RoleSource.Database,
                "union" => RoleSource.Union,
                _ => throw new InvalidOperationException($"Keel:Users:RoleSource must be token, database or union (got '{source}')."),
            };
        if (section["OperatorRole"] is { Length: > 0 } role) OperatorRole = role;
        if (section["EmailClaim"] is { Length: > 0 } email) EmailClaim = email;
        if (section["CacheSeconds"] is { Length: > 0 } cache)
            CacheDuration = TimeSpan.FromSeconds(Math.Clamp(int.Parse(cache, System.Globalization.CultureInfo.InvariantCulture), 0, 300));
        if (section["TouchSeconds"] is { Length: > 0 } touch)
            TouchInterval = TimeSpan.FromSeconds(Math.Clamp(int.Parse(touch, System.Globalization.CultureInfo.InvariantCulture), 30, 86400));
        return this;
    }

    /// <summary>Fails at startup when the operator role could be assigned or would grant tenant permissions (a code-defined role name).</summary>
    public void Validate(SecurityEngine security)
    {
        ArgumentNullException.ThrowIfNull(security);
        if (OperatorRole is { } role && (role.Length > UserRoleRules.MaxRoleLength || security.FindRole(role) is not null))
            throw new InvalidOperationException(
                $"Keel:Users:OperatorRole '{role}' must not be a role defined in code: operators are recognized from the token only.");
    }
}
