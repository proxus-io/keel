using System.Runtime.CompilerServices;
using Keel.Metadata;
using Keel.Security;

namespace Keel.Runtime.Security;

/// <summary>
/// Permissions of trusted server code (system sessions, repositories): an administrative role set — every type, object and member,
/// all predicates TRUE. The tenant predicate still applies to every statement.
/// </summary>
public static class SystemPermissions
{
    public const string RoleName = "keel:system";
    private static readonly ConditionalWeakTable<ModelRegistry, EffectivePermissions> Cache = [];

    public static EffectivePermissions For(ModelRegistry registry) => Cache.GetValue(registry, static r =>
        new SecurityEngine(r, [RoleDefinition.Create(RoleName).Administrative().Build()], null, systemMode: true).For([RoleName]));
}
