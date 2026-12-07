using Keel.Criteria;
using Keel.Views;

namespace DemoCenter.Module;

#region demo:relation-filters
/// <summary>
/// Saved filters across relations: each widget's criteria follows a relation end of <see cref="Machine"/> —
/// <c>{"relation":"installedIn","op":"any","where":{..}}</c> (the line's name), <c>feeds</c> (another machine), <c>documentedBy</c> with
/// <c>none</c>. Every hop is checked against the caller's permissions: a related object the caller cannot read never matches, and a widget
/// whose relation the caller cannot traverse (hidden FK member or entity) is not sent at all.
/// </summary>
public sealed class MachineRelationsDashboard : Dashboard
{
    public override string Name => "MachineRelations";

    public override void Configure(DashboardBuilder d) => d
        .Caption("Machine relations")
        .List("OnLine1", Machine.EntityId, l => l.Caption("Installed in Line 1").Take(10)
            .Where(Crit.Related("installedIn", Crit.Eq(Facility.Fields.Name, Operand.Of("Line 1")))))
        .List("FeedsWelder", Machine.EntityId, l => l.Caption("Feeds a welder").Take(10)
            .Where(Crit.Related("feeds", Crit.Contains(Machine.Fields.Name, "Welder"))))
        .Kpi("WithoutManual", Machine.EntityId, k => k.Caption("Machines without a manual").Count()
            .Where(Crit.NotRelated("documentedBy")))
        .List("InBodyShop", Facility.EntityId, l => l.Caption("Body Shop parts")
            .Where(Crit.Related("partOf", Crit.Eq(Facility.Fields.Name, Operand.Of("Body Shop")))));
}
#endregion
