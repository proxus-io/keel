namespace Sample.Host;

/// <summary>Fixed tenants and users of the local stack (deploy/keycloak/keel-realm.json uses the same ids; password "keel").</summary>
public static class DemoTenants
{
    public static readonly Guid TenantA = Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid TenantB = Guid.Parse("22222222-2222-2222-2222-222222222222");

    public static readonly Guid Admin = Guid.Parse("a0000000-0000-4000-8000-000000000001");
    public static readonly Guid Alice = Guid.Parse("a0000000-0000-4000-8000-000000000002");
    public static readonly Guid Bob = Guid.Parse("a0000000-0000-4000-8000-000000000003");
    public static readonly Guid Victor = Guid.Parse("a0000000-0000-4000-8000-000000000004");
    public static readonly Guid Tina = Guid.Parse("a0000000-0000-4000-8000-000000000005");
    /// <summary>sam (SalesRep, tenant A): sees and edits only his own products.</summary>
    public static readonly Guid Sam = Guid.Parse("a0000000-0000-4000-8000-000000000006");
}
