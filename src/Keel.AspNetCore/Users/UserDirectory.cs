using System.Collections.Concurrent;
using System.Security.Claims;
using Keel.Data.Postgres.Users;
using Keel.Runtime.I18n;
using Keel.Runtime.Users;
using Keel.Security;

namespace Keel.AspNetCore.Users;

/// <summary>The caller as resolved by the directory: effective user (roles per <see cref="RoleSource"/>), token and database roles.</summary>
public sealed record ResolvedCaller(CurrentUser User, IReadOnlyList<string> TokenRoles, IReadOnlyList<string> DatabaseRoles, string? Email);

/// <summary>
/// The per-request gate of the user directory (<c>Keel:Users:Enabled</c>), run by every Keel endpoint after the token was validated:
/// records the caller from the token (throttled: first sight on this node, changed identity or roles, or every
/// <see cref="KeelUsersOptions.TouchInterval"/>), refuses deactivated users (403 <see cref="UserMessageCodes.Deactivated"/>) and users of
/// suspended tenants (403 <see cref="UserMessageCodes.Suspended"/>; not the operator endpoints), and computes the effective roles. The
/// state is cached per node for <see cref="KeelUsersOptions.CacheDuration"/>; changes made through this node invalidate it at once.
/// </summary>
public sealed class UserDirectory(KeelRuntime runtime)
{
    private const int MaxEntries = 100_000;

    private sealed record Entry(DirectoryState State, long LoadedAt, long WrittenAt, string Identity);

    private readonly ConcurrentDictionary<(Guid Tenant, Guid User), Entry> _cache = new();
    private readonly PgUserDirectory _store = new(runtime.Postgres.DataSource);

    public KeelUsersOptions Options => runtime.Options.Users;

    /// <summary>Resolves the caller of <paramref name="operation"/> (see the class summary); throws 403 for deactivated users and suspended tenants.</summary>
    public async ValueTask<ResolvedCaller> ResolveAsync(ClaimsPrincipal principal, CurrentUser token, string operation, CancellationToken ct)
    {
        var options = Options;
        var name = UsersJson.DisplayName(principal.FindFirst(runtime.Options.Auth.UserNameClaim)?.Value);
        var email = UsersJson.Email(principal.FindFirst(options.EmailClaim)?.Value);
        var identity = string.Join('\u001f', [name ?? "", email ?? "", .. token.Roles]);
        var key = (token.TenantId, token.UserId);
        var now = runtime.Time.GetTimestamp();
        _cache.TryGetValue(key, out var entry);
        var touch = entry is null || entry.Identity != identity || runtime.Time.GetElapsedTime(entry.WrittenAt, now) >= options.TouchInterval;
        if (touch)
        {
            var state = await _store.TouchAsync(new TokenIdentity(token.TenantId, token.UserId, name, email, token.Roles), ct);
            entry = new Entry(state, now, now, identity);
            Store(key, entry);
        }
        else if (runtime.Time.GetElapsedTime(entry!.LoadedAt, now) >= options.CacheDuration)
        {
            var state = await _store.ReadAsync(token.TenantId, token.UserId, ct);
            if (state is null)
            {
                state = await _store.TouchAsync(new TokenIdentity(token.TenantId, token.UserId, name, email, token.Roles), ct);
                entry = new Entry(state, now, now, identity);
            }
            else
            {
                entry = entry with { State = state, LoadedAt = now };
            }
            Store(key, entry);
        }
        var current = entry!.State;
        if (!current.Active) throw UserAdminException.Forbidden(UserMessageCodes.Deactivated);
        if (current.TenantSuspended && !operation.StartsWith("tenants.", StringComparison.Ordinal))
            throw UserAdminException.Forbidden(UserMessageCodes.Suspended);
        var roles = UserRoleRules.Effective(options.RoleSource, token.Roles, current.Roles);
        var user = ReferenceEquals(roles, token.Roles) ? token : token with { Roles = roles };
        return new ResolvedCaller(user, token.Roles, current.Roles, email);
    }

    /// <summary>Forgets the cached state of one user (after a role or status change on this node).</summary>
    public void Invalidate(Guid tenantId, Guid userId) => _cache.TryRemove((tenantId, userId), out _);

    /// <summary>Forgets the cached state of every user of a tenant (after a suspension change on this node).</summary>
    public void InvalidateTenant(Guid tenantId)
    {
        foreach (var key in _cache.Keys)
            if (key.Tenant == tenantId) _cache.TryRemove(key, out _);
    }

    private void Store((Guid, Guid) key, Entry entry)
    {
        if (_cache.Count >= MaxEntries) _cache.Clear(); // bounded: a cleared cache only costs one read per user
        _cache[key] = entry;
    }
}
