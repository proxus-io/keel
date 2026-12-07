namespace Keel.Runtime.I18n;

/// <summary>
/// Message codes of tenant and user administration (problem <c>"code"</c>) with their English and Turkish templates.
/// <see cref="MessageCodes.Template"/> and <see cref="BuiltInTranslations.All"/> include them.
/// </summary>
public static class UserMessageCodes
{
    public const string Forbidden = "keel.forbidden.users";
    public const string Self = "keel.users.self";
    public const string NotAssignable = "keel.users.notAssignable";
    public const string Escalation = "keel.users.escalation";
    public const string Protected = "keel.users.protected";
    public const string LastAdministrator = "keel.users.lastAdministrator";
    public const string RoleSource = "keel.users.roleSource";
    public const string Deactivated = "keel.users.deactivated";
    public const string Suspended = "keel.tenants.suspended";
    public const string TenantName = "keel.tenants.name";

    /// <summary>English templates.</summary>
    public static IReadOnlyDictionary<string, string> English { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Forbidden] = "Administering users is not allowed.",
        [Self] = "You cannot change your own roles or status.",
        [NotAssignable] = "The role '{role}' cannot be assigned.",
        [Escalation] = "You cannot grant or remove '{role}': it exceeds your own permissions.",
        [Protected] = "Only administrators may change an administrator.",
        [LastAdministrator] = "The organization must keep at least one active administrator.",
        [RoleSource] = "Roles come from the identity provider; assign them there.",
        [Deactivated] = "Your account is deactivated.",
        [Suspended] = "Your organization is suspended.",
        [TenantName] = "Enter at most {max} characters without control characters.",
    };

    /// <summary>Turkish templates.</summary>
    public static IReadOnlyDictionary<string, string> Turkish { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [Forbidden] = "Kullanıcıları yönetme izniniz yok.",
        [Self] = "Kendi rollerinizi veya durumunuzu değiştiremezsiniz.",
        [NotAssignable] = "'{role}' rolü atanamaz.",
        [Escalation] = "'{role}' rolünü veremez veya kaldıramazsınız: kendi yetkilerinizi aşıyor.",
        [Protected] = "Bir yöneticiyi yalnızca yöneticiler değiştirebilir.",
        [LastAdministrator] = "Kuruluşta en az bir etkin yönetici kalmalıdır.",
        [RoleSource] = "Roller kimlik sağlayıcısından gelir; onları orada atayın.",
        [Deactivated] = "Hesabınız devre dışı bırakıldı.",
        [Suspended] = "Kuruluşunuz askıya alındı.",
        [TenantName] = "Denetim karakteri içermeyen en fazla {max} karakter girin.",
    };
}
