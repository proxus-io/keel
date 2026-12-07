namespace DemoCenter.Module;

/// <summary>The two demo tenants (fixed ids). Every persona belongs to one of them.</summary>
public static class DemoTenants
{
    public static readonly Guid Acme = Guid.Parse("aaaa0000-0000-4000-8000-000000000001");
    public static readonly Guid Globex = Guid.Parse("bbbb0000-0000-4000-8000-000000000002");
}
