using Keel.Data;
using Keel.Generated;
using Keel.Logic;
using Keel.Modules;
using Keel.Security;

namespace Keel.Runtime.Tests;

/// <summary>Global logic (order, AppliesTo evaluated once per entity), interface logic binding, group and app action permissions.</summary>
public sealed class ControllerRuntimeTests
{
    internal sealed class Counting(string name, int order, Func<EntityDescriptor, bool>? applies = null) : GlobalLogic
    {
        public int Calls;
        public string Name { get; } = name;
        public override int Order => order;
        public override bool AppliesTo(EntityDescriptor entity)
        {
            Interlocked.Increment(ref Calls);
            return applies?.Invoke(entity) ?? true;
        }
    }

    // Distinct types so that the (Order, full type name) tie-break is observable.
    internal sealed class Zeta : GlobalLogic { public override bool AppliesTo(EntityDescriptor entity) => entity.Id == Tool.EntityId; }
    internal sealed class Alpha : GlobalLogic { public override bool AppliesTo(EntityDescriptor entity) => entity.Id == Tool.EntityId; }

    private sealed class Extra(params GlobalLogic[] logic) : KeelModuleManifest
    {
        public override string Name => "Extra";
        public override IReadOnlyList<EntityDescriptor> Entities => [];
        public override IReadOnlyList<GlobalLogic> GlobalLogic => logic;
    }

    private static ModelRegistry With(params GlobalLogic[] logic) => new([.. KeelModules.All, new Extra(logic)]);

    private static IEnumerable<object> Sources(ModelRegistry registry, string entityId) =>
        registry.LogicOf(entityId).Select(l => l is BoundLogic b ? b.Logic : (object)l);

    [Fact]
    public void SampleLogic_RunsGlobalThenInterfaceThenEntityLogic()
    {
        Assert.Equal([typeof(LockedRowsLogic), typeof(ModifiedStampLogic), typeof(LockableLogic)],
            Sources(Registry, Tool.EntityId).Select(s => s.GetType()));
        Assert.Equal([typeof(LockedRowsLogic), typeof(ModifiedStampLogic), typeof(LockableLogic)],
            Sources(Registry, Forklift.EntityId).Select(s => s.GetType()));
        // Inherited ([EntityBase]) ModifiedAt: the global stamp first, then the entity's own logic.
        Assert.Equal([typeof(ModifiedStampLogic), typeof(InspectionLogic)], Sources(Registry, Inspection.EntityId).Select(s => s.GetType()));
        Assert.Equal([typeof(ProductLogic)], Sources(Registry, Product.EntityId).Select(s => s.GetType()));
        Assert.Empty(Registry.LogicOf(SensorReading.EntityId)); // telemetry has no session logic
        Assert.All(Registry.LogicOf(Tool.EntityId), l => Assert.Equal(Tool.EntityId, l.EntityId));
    }

    [Fact]
    public void GlobalLogic_IsOrderedByOrderThenTypeName_AndAppliesToRunsOncePerEntity()
    {
        var early = new Counting("early", -100);
        var late = new Counting("late", 100, e => e.Id == Tool.EntityId);
        var registry = With(late, new Zeta(), early, new Alpha());
        var entities = registry.Entities.Count(e => e.Kind == EntityKind.Entity);
        Assert.Equal((entities, entities), (early.Calls, late.Calls));

        var tool = Sources(registry, Tool.EntityId).ToList();
        Assert.Same(early, tool[0]);
        // Order 0 ties break by full type name (ordinal): Keel.Runtime.Tests...+Alpha < ...+Zeta < Sample.Inventory.ModifiedStampLogic.
        Assert.Equal([typeof(LockedRowsLogic), typeof(Alpha), typeof(Zeta), typeof(ModifiedStampLogic)], tool.Skip(1).Take(4).Select(s => s.GetType()));
        Assert.Same(late, tool[5]);
        Assert.IsType<LockableLogic>(tool[6]);
        Assert.Equal([early, typeof(ProductLogic)], Sources(registry, Product.EntityId).Select(s => s is Counting ? s : s.GetType()));

        for (var i = 0; i < 5; i++) _ = registry.LogicOf(Tool.EntityId);
        Assert.Equal((entities, entities), (early.Calls, late.Calls)); // never per lookup or row
    }

    [Fact]
    public async Task BoundGlobalLogic_ReceivesTheObject_AsIKeelEntityObject()
    {
        var veto = Registry.LogicOf(Tool.EntityId).Single(l => l is BoundLogic { Logic: LockedRowsLogic });
        Assert.Throws<ArgumentException>(() => veto.Created(new object(), null!));
        var locked = new DeleteContext(null!, null);
        await veto.Deleting(new Tool { Name = "Saw", Locked = true }, locked);
        Assert.Equal("This tool is locked and cannot be deleted.", Assert.Single(locked.Vetoes));
        var unlocked = new DeleteContext(null!, null);
        await veto.Deleting(new Forklift { Code = "F1" }, unlocked);
        Assert.Empty(unlocked.Vetoes);
    }

    [Fact]
    public void InterfaceActions_AreExpandedPerEntity_WithAGroupId()
    {
        foreach (var entity in new[] { Tool.EntityId, Forklift.EntityId })
        {
            var lockAction = Registry.FindAction(entity + ".Lock")!;
            Assert.Equal((entity, "Inventory.*.Lock", "Sample.Inventory.ILockable"), (lockAction.EntityId, lockAction.Group, lockAction.DeclaredFor));
            Assert.Equal(["Lock", "Unlock"], Registry.ActionsOf(entity).Select(a => a.Name));
        }
        Assert.True(Registry.IsActionGroup("Inventory.*.Lock"));
        Assert.False(Registry.IsActionGroup("Inventory.*.Nope"));
        var app = Assert.Single(Registry.AppActions);
        Assert.Equal(("Inventory.App.Recount", true, Selection.None, ActionKind.Popup), (app.Id, app.IsApp, app.Selection, app.Kind));
        Assert.Same(app, Registry.FindAction(app.Id));
        Assert.DoesNotContain(app, Registry.Actions);
    }

    private static SecurityEngine Engine(params RoleDefinition[] roles) => new(Registry, [.. Roles, .. roles]);

    [Fact]
    public void GroupIds_AllowAndDenyEveryExpandedCopy_DenyWins()
    {
        var engine = Engine(
            RoleDefinition.Create("Eq", PermissionPolicy.DenyAllByDefault).Allow(Tool.EntityId, Operations.CRUD).Allow(Forklift.EntityId, Operations.CRUD)
                .DenyAction("Inventory.*.Unlock").Build(),
            RoleDefinition.Create("Reader", PermissionPolicy.DenyAllByDefault).Allow(Tool.EntityId, Operations.Read)
                .AllowAction("Inventory.*.Lock").Build(),
            RoleDefinition.Create("OnlyForklift", PermissionPolicy.DenyAllByDefault).Allow(Forklift.EntityId, Operations.CRUD)
                .DenyAction("Inventory.Forklift.Lock").Build());
        bool Can(string role, string action) => engine.For([role]).CanExecute(Registry.FindAction(action)!);

        Assert.True(Can("Eq", "Inventory.Tool.Lock") && Can("Eq", "Inventory.Forklift.Lock"));
        Assert.False(Can("Eq", "Inventory.Tool.Unlock") || Can("Eq", "Inventory.Forklift.Unlock"));
        Assert.True(Can("Reader", "Inventory.Tool.Lock"));          // group allow without Write
        Assert.False(Can("Reader", "Inventory.Tool.Unlock"));       // follows Write, which Reader lacks
        Assert.False(Can("OnlyForklift", "Inventory.Forklift.Lock")); // exact deny of one copy
        Assert.True(Can("OnlyForklift", "Inventory.Forklift.Unlock"));
        Assert.False(engine.For(["Eq", SampleRoles.Administrator]).CanExecute(Registry.FindAction("Inventory.Tool.Unlock")!)); // deny wins over admin

        var bad = Assert.Throws<InvalidOperationException>(() => Engine(RoleDefinition.Create("Bad").DenyAction("Inventory.*.Nope").Build()));
        Assert.Contains("Inventory.*.Nope", bad.Message);
    }

    [Fact]
    public void AppActions_AreDeniedByDefault_AllowedExplicitlyOrForAdministrators()
    {
        var engine = Engine(
            RoleDefinition.Create("Runner", PermissionPolicy.DenyAllByDefault).AllowAction("Inventory.App.Recount").Build(),
            RoleDefinition.Create("Blocked", PermissionPolicy.AllowAllByDefault).DenyAction("Inventory.App.Recount").Build());
        var recount = Registry.FindAction("Inventory.App.Recount")!;
        Assert.False(engine.For([SampleRoles.Manager]).CanExecute(recount)); // AllowAllByDefault grants data, not app actions
        Assert.True(engine.For(["Runner"]).CanExecute(recount));
        Assert.True(engine.For([SampleRoles.Administrator]).CanExecute(recount));
        Assert.False(engine.For([SampleRoles.Administrator, "Blocked"]).CanExecute(recount));
    }
}
