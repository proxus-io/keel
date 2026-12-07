using Keel.Generated;
using Keel.Metadata;
using Keel.Runtime.Query;
using Keel.Runtime.Security;
using Keel.Runtime.Sql;
using Keel.Security;
using Sample.Security;

// This test assembly is a Keel host: KeelModules.All composes the three sample modules at compile time.
[assembly: Keel.KeelHost]

namespace Keel.Runtime.Tests;

/// <summary>Shared model, roles and fixed request context built from the real generated sample descriptors.</summary>
public static class TestModel
{
    public static readonly ModelRegistry Registry = new(KeelModules.All);
    public static readonly IReadOnlyList<RoleDefinition> Roles = [.. KeelModules.All.SelectMany(m => m.Roles)];
    public static readonly SecurityEngine Engine = new(Registry, Roles);

    public static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid OtherTenant = Guid.Parse("22222222-2222-2222-2222-222222222222");
    public static readonly Guid UserId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    public static readonly DateTimeOffset Now = new(2026, 12, 4, 10, 30, 0, TimeSpan.Zero);
    public static readonly CriteriaContext Context = new(UserId, Tenant, Now);

    public static readonly byte[] CursorKey = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];
    public static readonly SqlCompilerOptions Options = new() { CursorKey = CursorKey };
    public static readonly SqlCompiler Postgres = new(Registry, PostgresDialect.Instance, Options);
    public static readonly SqlCompiler ClickHouse = new(Registry, ClickHouseDialect.Instance, Options);

    public static EffectivePermissions As(params string[] roles) => Engine.For(roles);
    public static EntityPermissions As(EntityDescriptor entity, params string[] roles) => Engine.For(roles).For(entity);
    public static EntityPermissions Admin(EntityDescriptor entity) => As(entity, SampleRoles.Administrator);
}
