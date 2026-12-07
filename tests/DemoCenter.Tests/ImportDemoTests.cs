using DemoCenter.Module;
using Keel.Generated;
using Keel.Metadata;
using Keel.Runtime.Import;
using Keel.Runtime.Security;

namespace DemoCenter.Tests;

/// <summary>
/// The model facts the integration.import demo relies on (its e2e spec needs the demo stack): Product matches by Code, Contract has no
/// import, the clerk may import products without Price and never tickets, the viewer imports nothing.
/// </summary>
public sealed class ImportDemoTests
{
    private static readonly ModelRegistry Registry = new(KeelModules.All);
    private static readonly SecurityEngine Engine = new(Registry, [.. KeelModules.All.SelectMany(m => m.Roles)]);

    [Fact]
    public void Import_capabilities_of_the_demo_roles()
    {
        var product = Registry.Get(Product.EntityId);
        Assert.Equal(nameof(Product.Code), product.ImportKey?.Name);
        Assert.False(ImportRules.IsImportable(Registry, Registry.Get(Contract.EntityId)));
        Assert.True(ImportRules.IsImportable(Registry, product));

        var clerk = Engine.For([DemoRoles.Clerk]);
        Assert.True(ImportRules.CanImport(Registry, clerk, product));
        Assert.False(ImportRules.CanImport(Registry, clerk, Registry.Get(Ticket.EntityId)));
        Assert.Equal(ImportAccess.None, ImportRules.Access(clerk.For(product), product.FindMember(nameof(Product.Price))!)); // not offered in the mapping
        Assert.True(ImportRules.CanImport(Registry, Engine.For([DemoRoles.Manager]), Registry.Get(Ticket.EntityId)));
        Assert.False(ImportRules.CanImport(Registry, Engine.For([DemoRoles.Viewer]), product));
    }
}
