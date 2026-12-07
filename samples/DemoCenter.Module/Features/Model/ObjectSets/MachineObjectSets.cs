using Keel.Criteria;
using Keel.Views;

namespace DemoCenter.Module;

#region demo:object-sets
/// <summary>
/// A code-declared object set: <c>Demo.CriticalWelders</c>, read-only in the UI and usable wherever criteria are (<c>{"inSet":"Demo.CriticalWelders"}</c>
/// in lists, counts, exports, saved views, MCP and the natural-language filter). Every caller evaluates it with their own permissions.
/// The shared sets <c>BodyShopMachines</c> and <c>Line1Manuals</c> are stored ones (seeded by the host like a user saving them).
/// </summary>
public sealed class MachineObjectSets : EntityViews<Machine>
{
    public override void Configure(ViewsBuilder v) =>
        v.ObjectSet("CriticalWelders", s => s
            .Caption("Critical welders")
            .Where(Crit.Contains(Machine.Fields.Name, "Welder"))
            .SortBy(Machine.Fields.Name));
}
#endregion
