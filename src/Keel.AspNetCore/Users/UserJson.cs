using System.Text.Json;
using Keel.Data.Postgres.Users;
using Keel.Runtime.Security;
using Keel.Runtime.Users;

namespace Keel.AspNetCore.Users;

/// <summary>Hand-written JSON of the user and tenant administration responses (AOT: no serializer).</summary>
internal static class UserJson
{
    public static string Source(RoleSource mode) => mode switch
    {
        RoleSource.Database => "database",
        RoleSource.Union => "union",
        _ => "token",
    };

    /// <summary><c>{id,name,email?,active,firstSeen,lastSeen,roles,tokenRoles,effectiveRoles,administrative}</c> (email only when allowed).</summary>
    public static void WriteSummaryMembers(Utf8JsonWriter w, DirectoryUser user, SecurityEngine engine, RoleSource mode, bool includeEmail)
    {
        var effective = UserRoleRules.Effective(mode, user.TokenRoles, user.Roles);
        w.WriteString("id", user.UserId);
        Nullable(w, "name", user.DisplayName);
        if (includeEmail) Nullable(w, "email", user.Email);
        w.WriteBoolean("active", user.Active);
        w.WriteString("firstSeen", user.FirstSeen);
        w.WriteString("lastSeen", user.LastSeen);
        Strings(w, "roles", user.Roles);
        Strings(w, "tokenRoles", user.TokenRoles);
        Strings(w, "effectiveRoles", effective);
        w.WriteBoolean("administrative", UserRoleRules.IsAdministrative(engine, effective));
    }

    /// <summary>The detail document: summary + version, self, what the caller may change and the assignable roles.</summary>
    public static void WriteDetail(Utf8JsonWriter w, DirectoryUser user, SecurityEngine engine, RoleSource mode, Guid callerId,
        EffectivePermissions caller)
    {
        var roles = user.ToRoles();
        var cannot = UserRoleRules.CannotEdit(engine, mode, callerId, caller, roles);
        w.WriteStartObject();
        WriteSummaryMembers(w, user, engine, mode, includeEmail: true);
        w.WriteNumber("version", user.Version);
        w.WriteBoolean("self", user.UserId == callerId);
        w.WriteBoolean("canEdit", cannot is null && mode != RoleSource.Token);
        w.WriteBoolean("canChangeStatus", cannot is null);
        Nullable(w, "editReason", mode == RoleSource.Token ? Keel.Runtime.I18n.UserMessageCodes.RoleSource : cannot);
        w.WriteString("roleSource", Source(mode));
        w.WriteStartArray("assignable");
        foreach (var option in UserRoleRules.Options(engine, mode, callerId, caller, roles))
        {
            w.WriteStartObject();
            w.WriteString("name", option.Name);
            w.WriteBoolean("administrative", option.Administrative);
            w.WriteBoolean("assigned", option.Assigned);
            w.WriteBoolean("canChange", option.CanChange);
            Nullable(w, "reason", option.Reason);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }

    public static void WriteTenant(Utf8JsonWriter w, TenantInfo t)
    {
        w.WriteStartObject();
        w.WriteString("id", t.TenantId);
        Nullable(w, "displayName", t.DisplayName);
        w.WriteString("createdAt", t.CreatedAt);
        w.WriteNumber("userCount", t.UserCount);
        w.WriteNumber("activeUserCount", t.ActiveUserCount);
        w.WriteBoolean("suspended", t.Suspended);
        w.WriteNumber("version", t.Version);
        w.WriteEndObject();
    }

    public static void Strings(Utf8JsonWriter w, string name, IEnumerable<string> values)
    {
        w.WriteStartArray(name);
        foreach (var v in values) w.WriteStringValue(v);
        w.WriteEndArray();
    }

    public static void Nullable(Utf8JsonWriter w, string name, string? value)
    {
        if (value is null) w.WriteNull(name); else w.WriteString(name, value);
    }
}
