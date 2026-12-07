using Keel.Criteria;
using Keel.Security;
using static Keel.Security.Operations;

namespace Keel.Integration.Tests;

/// <summary>Roles of <see cref="ControllerTests"/>: interface action groups, app actions and the trust rules of global logic.</summary>
public static class ControllerTestRoles
{
    /// <summary>Tools and forklifts fully editable; every expanded Unlock denied through the group id <c>Inventory.*.Unlock</c>.</summary>
    public const string EquipmentClerk = "TestEquipmentClerk";
    /// <summary>Tools readable only; the Lock group allowed (AllowAction grants no data access: targets must still be writable).</summary>
    public const string EquipmentReader = "TestEquipmentReader";
    /// <summary>Equipment readable; the app action <c>Inventory.App.Recount</c> explicitly allowed.</summary>
    public const string AppRunner = "TestAppRunner";
    /// <summary>Tools editable except the one named <see cref="FrozenTool"/> (object write deny).</summary>
    public const string ToolEditor = "TestToolEditor";
    public const string FrozenTool = "Frozen";

    public static IReadOnlyList<RoleDefinition> All { get; } =
    [
        RoleDefinition.Create(EquipmentClerk, PermissionPolicy.DenyAllByDefault)
            .Allow(Tool.EntityId, CRUD | Navigate).Allow(Forklift.EntityId, CRUD | Navigate)
            .DenyAction("Inventory.*.Unlock")
            .Build(),
        RoleDefinition.Create(EquipmentReader, PermissionPolicy.DenyAllByDefault)
            .Allow(Tool.EntityId, Read | Navigate)
            .AllowAction("Inventory.*.Lock")
            .Build(),
        RoleDefinition.Create(AppRunner, PermissionPolicy.DenyAllByDefault)
            .Allow(Tool.EntityId, Read | Navigate).Allow(Forklift.EntityId, Read | Navigate)
            .AllowAction("Inventory.App.Recount")
            .Build(),
        RoleDefinition.Create(ToolEditor, PermissionPolicy.DenyAllByDefault)
            .Allow(Tool.EntityId, Read | Write | Create | Navigate)
            .DenyObjects(Tool.EntityId, Crit.Eq(Tool.Fields.Name, Operand.Of(FrozenTool)), Write)
            .Build(),
    ];
}
