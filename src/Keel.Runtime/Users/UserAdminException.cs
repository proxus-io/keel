using Keel.Runtime.I18n;

namespace Keel.Runtime.Users;

/// <summary>A refused user or tenant administration request: 403 (<see cref="UserMessageCodes"/>) or 409 (last administrator, role source).</summary>
public sealed class UserAdminException(int statusCode, string code, string? role = null)
    : KeelException(statusCode, I18n.TextSource.Format(MessageCodes.Template(code), [("role", role ?? "")]))
{
    public override string? Code { get; init; } = code;

    /// <summary>The role the refusal is about (null for user-level refusals).</summary>
    public string? Role { get; } = role;

    public static UserAdminException Forbidden(string code, string? role = null) => new(403, code, role) { Args = Arg(role) };

    public static UserAdminException Conflict(string code) => new(409, code);

    private static IReadOnlyList<MessageArg> Arg(string? role) => role is null ? [] : [new MessageArg("role", role)];
}
