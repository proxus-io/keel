using Keel.Logic;

namespace Sample.Inventory;

/// <summary>Stamps the inherited <see cref="AuditedEntity"/> columns of <see cref="Inspection"/>.</summary>
public sealed class InspectionLogic : EntityLogic<Inspection>
{
    public override void OnCreated(Inspection inspection, LogicContext context)
    {
        inspection.CreatedAt = context.Now;
        inspection.CreatedBy = context.User.UserId;
    }

    public override ValueTask OnSaving(Inspection inspection, SaveContext context)
    {
        if (!context.IsNew && context.ChangedMembers.Count > 0) inspection.ModifiedAt = context.Now;
        return default;
    }
}
