using Keel.Runtime.I18n;
using Keel.Runtime.Security;

namespace Keel.Runtime.Users;

/// <summary>Where a request's effective roles come from (<c>Keel:Users:RoleSource</c>).</summary>
public enum RoleSource : byte
{
    /// <summary>The token's role claims only (the identity provider decides; database assignments have no effect).</summary>
    Token,
    /// <summary>The roles assigned in the user directory only (token roles are ignored).</summary>
    Database,
    /// <summary>Token roles plus the roles assigned in the user directory.</summary>
    Union,
}

/// <summary>A user as the role rules see it: id, status, last seen token roles and database-assigned roles.</summary>
public sealed record UserRoles(Guid UserId, bool Active, IReadOnlyList<string> TokenRoles, IReadOnlyList<string> DatabaseRoles);

/// <summary>Why a role cannot be changed by a caller (null = it can).</summary>
public sealed record RoleOption(string Name, bool Administrative, bool Assigned, string? Reason)
{
    public bool CanChange => Reason is null;
}

/// <summary>
/// Pure rules of database role assignment (privilege-escalation guards). A caller with <see cref="EffectivePermissions.CanAdminUsers"/>
/// changing user T:
/// <list type="number">
/// <item>never themself (<see cref="UserMessageCodes.Self"/>: no self-elevation, no self-lockout);</item>
/// <item>a non-administrative caller never changes an administrative T (<see cref="UserMessageCodes.Protected"/>);</item>
/// <item>every role added or removed is code-defined and <c>Assignable()</c> (<see cref="UserMessageCodes.NotAssignable"/>; removing a role
/// that no longer exists in code is always allowed: it grants nothing);</item>
/// <item>administrative roles are added or removed by administrative callers only, and a non-administrative caller adds or removes only
/// roles it holds itself — never more than it has (<see cref="UserMessageCodes.Escalation"/>);</item>
/// <item>the tenant keeps at least one active administrator (<see cref="UserMessageCodes.LastAdministrator"/>, checked by the store with
/// the tenant row locked).</item>
/// </list>
/// In <see cref="RoleSource.Token"/> mode assignments have no effect and are refused (409 <see cref="UserMessageCodes.RoleSource"/>).
/// </summary>
public static class UserRoleRules
{
    public const int MaxRoles = 64;
    public const int MaxRoleLength = 128;

    /// <summary>The effective roles of a request: token, database or both (token order first, de-duplicated).</summary>
    public static IReadOnlyList<string> Effective(RoleSource mode, IReadOnlyList<string> token, IReadOnlyList<string> database) => mode switch
    {
        RoleSource.Token => token,
        RoleSource.Database => database,
        _ => database.Count == 0 ? token : [.. token.Concat(database).Distinct(StringComparer.Ordinal)],
    };

    /// <summary>Is the user (by its last known roles) an active administrator under <paramref name="mode"/>?</summary>
    public static bool IsActiveAdministrator(SecurityEngine engine, RoleSource mode, UserRoles user) =>
        user.Active && IsAdministrative(engine, Effective(mode, user.TokenRoles, user.DatabaseRoles));

    public static bool IsAdministrative(SecurityEngine engine, IEnumerable<string> roles) =>
        roles.Any(r => engine.FindRole(r)?.IsAdministrative == true);

    /// <summary>The code-defined administrative role names (the store filters administrator candidates with them).</summary>
    public static IReadOnlyList<string> AdministrativeRoles(SecurityEngine engine) =>
        [.. engine.Roles.Where(r => r.IsAdministrative).Select(r => r.Name).Order(StringComparer.Ordinal)];

    /// <summary>
    /// Why <paramref name="caller"/> cannot change <paramref name="target"/> at all (roles or status): self, or an administrative target of
    /// a non-administrative caller. Null when it can (role-level rules still apply).
    /// </summary>
    public static string? CannotEdit(SecurityEngine engine, RoleSource mode, Guid callerId, EffectivePermissions caller, UserRoles target)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(target);
        if (!caller.CanAdminUsers) return UserMessageCodes.Forbidden;
        if (target.UserId == callerId) return UserMessageCodes.Self;
        if (!caller.IsAdministrative && IsAdministrative(engine, Effective(mode, target.TokenRoles, target.DatabaseRoles)))
            return UserMessageCodes.Protected;
        return null;
    }

    /// <summary>Why <paramref name="caller"/> cannot add or remove <paramref name="role"/> (null = it can; user-level rules aside).</summary>
    public static string? CannotChangeRole(SecurityEngine engine, EffectivePermissions caller, string role, bool removing = false)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(caller);
        if (engine.FindRole(role) is not { } definition) return removing ? null : UserMessageCodes.NotAssignable;
        if (!definition.IsAssignable) return UserMessageCodes.NotAssignable;
        if (definition.IsAdministrative && !caller.IsAdministrative) return UserMessageCodes.Escalation;
        if (!caller.IsAdministrative && !caller.Roles.Contains(role, StringComparer.Ordinal)) return UserMessageCodes.Escalation;
        return null;
    }

    /// <summary>The assignable roles with what <paramref name="caller"/> may do with each for <paramref name="target"/> (UI checkboxes).</summary>
    public static IReadOnlyList<RoleOption> Options(SecurityEngine engine, RoleSource mode, Guid callerId, EffectivePermissions caller, UserRoles target)
    {
        var edit = mode == RoleSource.Token ? UserMessageCodes.RoleSource : CannotEdit(engine, mode, callerId, caller, target);
        var options = new List<RoleOption>();
        foreach (var role in engine.Roles.Where(r => r.IsAssignable).OrderBy(r => r.Name, StringComparer.Ordinal))
        {
            var assigned = target.DatabaseRoles.Contains(role.Name, StringComparer.Ordinal);
            options.Add(new RoleOption(role.Name, role.IsAdministrative, assigned, edit ?? CannotChangeRole(engine, caller, role.Name, assigned)));
        }
        return options;
    }

    /// <summary>
    /// Validates a replacement of <paramref name="target"/>'s database roles with <paramref name="requested"/> and returns the new, sorted
    /// set. Throws <see cref="UserAdminException"/> (403 / 409) on the first violated rule. The last-administrator rule is checked by the
    /// caller with <see cref="WouldRemoveLastAdministrator"/>.
    /// </summary>
    public static IReadOnlyList<string> PlanRoles(SecurityEngine engine, RoleSource mode, Guid callerId, EffectivePermissions caller,
        UserRoles target, IEnumerable<string> requested)
    {
        ArgumentNullException.ThrowIfNull(requested);
        if (mode == RoleSource.Token) throw UserAdminException.Conflict(UserMessageCodes.RoleSource);
        if (CannotEdit(engine, mode, callerId, caller, target) is { } refused) throw UserAdminException.Forbidden(refused);
        var next = requested.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        if (next.Count > MaxRoles) throw new KeelQueryException($"At most {MaxRoles} roles.") { Field = "roles" };
        foreach (var role in next.Except(target.DatabaseRoles, StringComparer.Ordinal))
            if (CannotChangeRole(engine, caller, role) is { } code) throw UserAdminException.Forbidden(code, role);
        foreach (var role in target.DatabaseRoles.Except(next, StringComparer.Ordinal))
            if (CannotChangeRole(engine, caller, role, removing: true) is { } code) throw UserAdminException.Forbidden(code, role);
        return next;
    }

    /// <summary>Validates an activation / deactivation of <paramref name="target"/> (self and administrator protection).</summary>
    public static void CheckStatusChange(SecurityEngine engine, RoleSource mode, Guid callerId, EffectivePermissions caller, UserRoles target)
    {
        if (CannotEdit(engine, mode, callerId, caller, target) is { } refused) throw UserAdminException.Forbidden(refused);
    }

    /// <summary>
    /// True when <paramref name="before"/> is an active administrator, <paramref name="after"/> is not, and none of the
    /// <paramref name="others"/> (the tenant's other users) is an active administrator.
    /// </summary>
    public static bool WouldRemoveLastAdministrator(SecurityEngine engine, RoleSource mode, UserRoles before, UserRoles after,
        IEnumerable<UserRoles> others) =>
        IsActiveAdministrator(engine, mode, before) && !IsActiveAdministrator(engine, mode, after)
        && !others.Any(o => o.UserId != before.UserId && IsActiveAdministrator(engine, mode, o));

    /// <summary>The audit <c>changes</c> of a role change: <c>[{"m":"roles","o":[..],"n":[..]}]</c>.</summary>
    public static string AuditRoles(IReadOnlyList<string> before, IReadOnlyList<string> after) => Audit(w =>
    {
        w.WriteString("m", "roles");
        w.WriteStartArray("o");
        foreach (var r in before) w.WriteStringValue(r);
        w.WriteEndArray();
        w.WriteStartArray("n");
        foreach (var r in after) w.WriteStringValue(r);
        w.WriteEndArray();
    });

    /// <summary>The audit <c>changes</c> of a status change: <c>[{"m":"active","o":bool,"n":bool}]</c>.</summary>
    public static string AuditFlag(string member, bool before, bool after) => Audit(w =>
    {
        w.WriteString("m", member);
        w.WriteBoolean("o", before);
        w.WriteBoolean("n", after);
    });

    /// <summary>The audit <c>changes</c> of a text change: <c>[{"m":member,"o":..,"n":..}]</c>.</summary>
    public static string AuditText(string member, string? before, string? after) => Audit(w =>
    {
        w.WriteString("m", member);
        if (before is null) w.WriteNull("o"); else w.WriteString("o", before);
        if (after is null) w.WriteNull("n"); else w.WriteString("n", after);
    });

    private static string Audit(Action<System.Text.Json.Utf8JsonWriter> write)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>(256);
        using (var w = new System.Text.Json.Utf8JsonWriter(buffer))
        {
            w.WriteStartArray();
            w.WriteStartObject();
            write(w);
            w.WriteEndObject();
            w.WriteEndArray();
        }
        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
