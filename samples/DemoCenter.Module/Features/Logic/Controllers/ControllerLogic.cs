using System.ComponentModel.DataAnnotations;
using Keel;
using Keel.Data;
using Keel.Logic;
using Keel.Metadata;
using DataType = Keel.Metadata.DataType;

namespace DemoCenter.Module;

#region demo:global-stamp
/// <summary>
/// Global logic (XAF: an ObjectSpace-wide controller): runs for <b>every</b> entity of every module that has a <c>ModifiedAt</c>
/// date-time member. <see cref="AppliesTo"/> is evaluated once per entity at startup, never per row; the hook writes through the
/// descriptor's generated accessors (no reflection). The values are trusted like entity logic writes: ModifiedAt / ModifiedBy are
/// ReadOnly for every caller, yet the logic may set them.
/// </summary>
public sealed class StampModifiedLogic : GlobalLogic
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
#endregion

#region demo:global-locked
/// <summary>Global logic: a row whose boolean <c>Locked</c> member is set cannot be deleted — vehicles, tools, and also issues.</summary>
public sealed class LockedRowsLogic : GlobalLogic
{
    public override int Order => -10; // runs before StampModifiedLogic (Order 0); ties are ordered by class name

    public override bool AppliesTo(EntityDescriptor entity) => entity.FindMember("Locked") is { DataType: DataType.Boolean };

    public override ValueTask OnDeleting(IKeelEntityObject obj, DeleteContext context)
    {
        if (obj.GetValue("Locked") is true) context.Veto($"This {obj.Entity.Caption.ToLowerInvariant()} is locked and cannot be deleted.");
        return default;
    }
}
#endregion

#region demo:interface-logic
/// <summary>Interface logic: a locked object may only be unlocked. Bound to Vehicle and Tool by the generator.</summary>
public sealed class LockableLogic : InterfaceLogic<ILockable>
{
    private static readonly HashSet<string> Allowed = [nameof(ILockable.Locked), "ModifiedAt", "ModifiedBy"];

    public override void Validate(ILockable obj, ValidateContext context)
    {
        if (!context.IsNew && obj.Locked && context.ChangedMembers.Any(m => !Allowed.Contains(m)))
            context.Error("This object is locked: unlock it before changing it.");
    }
}
#endregion

#region demo:interface-actions
/// <summary>
/// Interface actions: expanded per entity to <c>Demo.Vehicle.Lock</c>, <c>Demo.Tool.Lock</c>, ... (so permissions, $actions and audit stay
/// per entity). The group id <c>Demo.*.Unlock</c> denies every Unlock copy at once (see the Clerk role).
/// </summary>
public sealed class LockableActions : InterfaceActions<ILockable>
{
    [Action(Caption = "Lock", Selection = Selection.Multiple, Icon = "lock", Order = 1,
        TargetCriteria = """{"field":"Locked","op":"eq","value":false}""")]
    public ValueTask Lock(ActionContext<ILockable> context)
    {
        foreach (var target in context.Targets) target.Locked = true;
        context.Message = $"{context.Targets.Count} locked.";
        return default;
    }

    [Action(Caption = "Unlock", Selection = Selection.Multiple, Icon = "arrow-back-up", Order = 2,
        TargetCriteria = """{"field":"Locked","op":"eq","value":true}""")]
    public ValueTask Unlock(ActionContext<ILockable> context)
    {
        foreach (var target in context.Targets) target.Locked = false;
        context.Message = $"{context.Targets.Count} unlocked.";
        return default;
    }
}
#endregion

#region demo:app-action
/// <summary>Parameters of <see cref="DemoAppActions.RecalculateKpis"/> (popup form generated from this class).</summary>
[ParametersObject(Caption = "Recalculate demo KPIs")]
public sealed partial class KpiParameters
{
    [Range(1, 365)]
    [Member(Caption = "Period (days)")]
    public int PeriodDays { get; set; } = 30;

    public bool IncludeLocked { get; set; } = true;
}

/// <summary>
/// App actions (XAF: WindowController actions): no entity, no targets; id <c>Demo.App.{Method}</c>. Denied unless a role allows them
/// (the Manager role does; administrators may run everything); listed in the header "Actions" menu and the command palette.
/// </summary>
public sealed class DemoAppActions : AppActions
{
    public const string RecalculateKpisId = "Demo.App.RecalculateKpis";

    [Action(Caption = "Recalculate demo KPIs", Icon = "calculator")]
    public async ValueTask RecalculateKpis(AppActionContext context, KpiParameters parameters)
    {
        // Reads run with the caller's permissions, like everything in an action.
        var vehicles = await context.Session.QueryAsync<Vehicle>(take: 1000, cancellationToken: context.Aborted);
        var tools = await context.Session.QueryAsync<Tool>(take: 1000, cancellationToken: context.Aborted);
        var since = context.Now.AddDays(-parameters.PeriodDays);
        var assets = vehicles.Where(v => parameters.IncludeLocked || !v.Locked).Count() + tools.Count(t => parameters.IncludeLocked || !t.Locked);
        var changed = vehicles.Count(v => v.ModifiedAt >= since) + tools.Count(t => t.ModifiedAt >= since);
        context.Message = $"KPIs for the last {parameters.PeriodDays} days: {assets} assets, {changed} changed.";
    }
}
#endregion
