using System.Collections.Frozen;
using Keel.AspNetCore.Auth;
using Keel.Runtime;
using Keel.Runtime.I18n;
using Keel.Security;

namespace Keel.AspNetCore.Http;

/// <summary>An administrator viewing the API as other roles: who (<see cref="Admin"/>), as what, until when, under which token id.</summary>
public sealed record ViewAsInfo(Guid Admin, string AdminName, IReadOnlyList<string> Roles, Guid? UserId, DateTimeOffset ExpiresAt, Guid Id)
{
    /// <summary>The administrator's own roles: a deny in them (e.g. <c>DenyHistory</c>, which wins over administrative) still applies
    /// under view-as — viewing as a role must never read more than the administrator may.</summary>
    public IReadOnlyList<string> AdminRoles { get; init; } = [];
}

/// <summary>
/// Resolves the <c>X-Keel-View-As</c> header of a request (after the bearer token was validated). The token must verify (HMAC, constant
/// time), be unexpired, belong to the caller's tenant and to the caller, and the caller must still be administrative; anything else is
/// 403 <c>keel.viewAs.invalid</c> (one constant answer). Only read operations are allowed (<see cref="ReadOnlyOperations"/>); everything
/// else — writes, actions, export, <c>new</c>, variants, view layers and the security endpoints themselves — is 403
/// <c>keel.viewAs.readOnly</c>. The request then runs as the viewed roles (and user id, else <see cref="Guid.Empty"/>).
/// </summary>
public static class ViewAsGate
{
    public const string Header = "X-Keel-View-As";

    /// <summary>The <see cref="KeelHandler"/> operations allowed under view-as.</summary>
    public static readonly FrozenSet<string> ReadOnlyOperations = new[]
    {
        "meta", "query", "lookup", "get", "history", "collection.query", "file.download", "attachment.list", "attachment.download", "telemetry.query", "events", "branding", "branding.asset", "settings",
        "me", "users.lookup", "alarms", "alarms.summary", "alarm.get", "semantic.context", "graph.neighbors", "graph.expand", "graph.path",
        "series.query", "series.latest", "dashboards.query", "objectSets", "objectSet.get", "objectSet.rows", "objectSet.count",
        "dashboards", "dashboard.get", "dashboard.versions", "dashboard.version",
    }.ToFrozenSet(StringComparer.Ordinal);

    internal static (CurrentUser User, ViewAsInfo Info) Resolve(KeelRuntime runtime, CurrentUser caller, string? token, string operation)
    {
        var options = runtime.Options.Security;
        if (!options.Tools || options.ViewAsKey is not { Length: >= 32 } key || !ViewAsToken.TryRead(key, token, out var claims)
            || claims.ExpiresAt <= runtime.Time.GetUtcNow() || claims.Tenant != caller.TenantId || claims.Admin != caller.UserId
            || !runtime.Security.For(caller).IsAdministrative)
            throw Invalid();
        if (!ReadOnlyOperations.Contains(operation)) throw ReadOnly();
        var user = new CurrentUser(claims.UserId ?? Guid.Empty, claims.Tenant, claims.UserName ?? "view-as", claims.Roles);
        return (user, new ViewAsInfo(caller.UserId, caller.UserName, claims.Roles, claims.UserId, claims.ExpiresAt, claims.Id)
        {
            AdminRoles = caller.Roles,
        });
    }

    private static KeelForbiddenException Invalid() =>
        new(MessageCodes.Template(MessageCodes.ViewAsInvalid)) { Code = MessageCodes.ViewAsInvalid };

    internal static KeelForbiddenException ReadOnly() =>
        new(MessageCodes.Template(MessageCodes.ViewAsReadOnly)) { Code = MessageCodes.ViewAsReadOnly };
}
