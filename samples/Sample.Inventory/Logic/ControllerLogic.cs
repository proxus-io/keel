using System.ComponentModel.DataAnnotations;
using Keel;
using Keel.Data;
using Keel.Logic;
using Keel.Metadata;
using DataType = Keel.Metadata.DataType;

namespace Sample.Inventory;

/// <summary>
/// Global logic (every entity of every module): stamps <c>ModifiedAt</c> / <c>ModifiedBy</c> on updates of any entity that has such
/// members. <see cref="AppliesTo"/> runs once per entity at startup; the hook writes through descriptor accessors (no reflection).
/// </summary>
public sealed class ModifiedStampLogic : GlobalLogic
{
    public override bool AppliesTo(EntityDescriptor entity) => entity.FindMember("ModifiedAt") is { DataType: DataType.DateTime };

    public override ValueTask OnSaving(IKeelEntityObject obj, SaveContext context)
    {
        if (context.IsNew || context.ChangedMembers.Count == 0) return default;
        obj.SetValue("ModifiedAt", context.Now);
        if (obj.Entity.FindMember("ModifiedBy") is { DataType: DataType.Guid } by) obj.SetValue(by, context.User.UserId);
        return default;
    }
}

/// <summary>Global logic: objects whose boolean <c>Locked</c> member is set cannot be deleted, whatever their type.</summary>
public sealed class LockedRowsLogic : GlobalLogic
{
    public override int Order => -10;

    public override bool AppliesTo(EntityDescriptor entity) => entity.FindMember("Locked") is { DataType: DataType.Boolean };

    public override ValueTask OnDeleting(IKeelEntityObject obj, DeleteContext context)
    {
        if (obj.GetValue("Locked") is true) context.Veto($"This {obj.Entity.Caption.ToLowerInvariant()} is locked and cannot be deleted.");
        return default;
    }
}

/// <summary>Interface logic: a locked object can only be unlocked (bound to every <see cref="ILockable"/> entity).</summary>
public sealed class LockableLogic : InterfaceLogic<ILockable>
{
    private static readonly HashSet<string> Allowed = [nameof(ILockable.Locked), "ModifiedAt", "ModifiedBy"];

    public override void Validate(ILockable obj, ValidateContext context)
    {
        if (!context.IsNew && obj.Locked && context.ChangedMembers.Any(m => !Allowed.Contains(m)))
            context.Error("This object is locked: unlock it before changing it.");
    }
}

/// <summary>Interface actions: <c>Inventory.Tool.Lock</c>, <c>Inventory.Forklift.Lock</c>, ... (group <c>Inventory.*.Lock</c>).</summary>
public sealed class LockableActions : InterfaceActions<ILockable>
{
    [Action(Caption = "Lock", Selection = Selection.Multiple, Icon = "lock", Order = 50,
        TargetCriteria = """{"field":"Locked","op":"eq","value":false}""")]
    public ValueTask Lock(ActionContext<ILockable> context)
    {
        foreach (var target in context.Targets) target.Locked = true;
        context.Message = $"{context.Targets.Count} locked.";
        return default;
    }

    [Action(Caption = "Unlock", Selection = Selection.Multiple, Order = 51,
        TargetCriteria = """{"field":"Locked","op":"eq","value":true}""")]
    public ValueTask Unlock(ActionContext<ILockable> context)
    {
        foreach (var target in context.Targets) target.Locked = false;
        context.Message = $"{context.Targets.Count} unlocked.";
        return default;
    }
}

/// <summary>Parameters of <see cref="InventoryAppActions.Recount"/>.</summary>
[ParametersObject(Caption = "Recount equipment")]
public sealed partial class RecountParameters
{
    public bool IncludeLocked { get; set; } = true;

    [StringLength(100)]
    public string? Note { get; set; }
}

/// <summary>App actions (no entity): <c>Inventory.App.Recount</c>. Denied unless a role allows them (or is administrative).</summary>
public sealed class InventoryAppActions : AppActions
{
    [Action(Caption = "Recount equipment", Icon = "calculator")]
    public async ValueTask Recount(AppActionContext context, RecountParameters parameters)
    {
        var tools = await context.Session.QueryAsync<Tool>(take: 1000, cancellationToken: context.Aborted);
        var forklifts = await context.Session.QueryAsync<Forklift>(take: 1000, cancellationToken: context.Aborted);
        var count = parameters.IncludeLocked
            ? tools.Count + forklifts.Count
            : tools.Count(t => !t.Locked) + forklifts.Count(f => !f.Locked);
        context.Message = $"{count} equipment item(s) counted.";
    }
}
