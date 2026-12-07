using DemoCenter.Module;
using Keel.AspNetCore;
using Keel.Criteria;
using Keel.Data.Postgres;
using Keel.Data.Postgres.ObjectSets;
using Keel.Runtime.ObjectSets;
using Keel.Views;

namespace DemoCenter.Host.Seeding;

#region demo:object-set-seed
/// <summary>
/// Feature model.object-sets: two sets the Acme admin shares with the organization, stored like a save from the list toolbar.
/// <c>BodyShopMachines</c> follows two relations (line, then area); <c>Line1Manuals</c> traverses from the machines on Line 1 to their
/// manuals. The lines persona evaluates the same sets with its own permissions: fewer machines, and no manuals at all. Runs only while
/// Acme has no <c>BodyShopMachines</c>.
/// </summary>
internal static class ObjectSetSeed
{
    public static async Task<string?> RunAsync(KeelRuntime runtime, CancellationToken cancellationToken = default)
    {
        var admin = DemoPersonas.Admin;
        await using var session = runtime.OpenSession(new Keel.Security.CurrentUser(admin.UserId, admin.TenantId, admin.Id, admin.Roles));
        var store = new PgObjectSetStore(runtime.Postgres.DataSource);
        if ((await store.FindAsync(session.Context, runtime.Registry, ["BodyShopMachines"], cancellationToken)).Count > 0) return null;
        var bodyShop = Crit.Related("installedIn", Crit.Related("partOf", Crit.Eq(Facility.Fields.Name, Operand.Of("Body Shop"))));
        var line1 = Crit.Related("installedIn", Crit.Eq(Facility.Fields.Name, Operand.Of("Line 1")));
        await CreateAsync(session, "BodyShopMachines", "Body Shop machines", "Body Shop makineleri", bodyShop, [], cancellationToken);
        await CreateAsync(session, "Line1Manuals", "Manuals of Line 1 machines", "Hat 1 makinelerinin kılavuzları", line1,
            [new ObjectSetStep("documentedBy", ObjectSetDirection.Out)], cancellationToken);
        await session.CommitAsync(cancellationToken);
        return "model.object-sets: two shared sets";
    }

    private static Task CreateAsync(KeelSession session, string name, string en, string tr, CriteriaNode criteria, ObjectSetStep[] traverse,
        CancellationToken cancellationToken)
    {
        var json = ObjectSetJson.DefinitionJson(criteria, traverse, [], new Dictionary<string, string>(StringComparer.Ordinal) { ["en"] = en, ["tr"] = tr });
        return PgObjectSetStore.CreateAsync(session, new ObjectSetWrite(name, ObjectSetKind.Tenant, Machine.EntityId, en, json), cancellationToken);
    }
}
#endregion
