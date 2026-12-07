using Keel;
using Keel.Criteria;
using Keel.Security;
using static Keel.Security.Operations;

[assembly: KeelModule("Probe", DependsOn = ["Inventory"])]

namespace Keel.Data.Tests.Probe;

/// <summary>Roles used by the integration tests (reference-path write scope).</summary>
public static class ProbeRoles
{
    public const string BucketKeeper = "ProbeBucketKeeper";
    /// <summary>Full access to the dependent lookup probes, but Town.Active (a field of Depot.TownId's data source) is unreadable.</summary>
    public const string TownBlind = "ProbeTownBlind";

    [KeelRoles]
    public static IEnumerable<RoleDefinition> Roles() =>
    [
        // May edit probes only while they sit in a bucket the user owns (write predicate over a reference path).
        RoleDefinition.Create(BucketKeeper)
            .Allow(Bucket.EntityId, Read | Navigate)
            .Allow(AllTypes.EntityId, Read | Navigate)
            .AllowObjects(AllTypes.EntityId, Crit.IsCurrentUser("Bucket." + Bucket.Fields.OwnerId), Write)
            .Build(),
        RoleDefinition.Create(TownBlind)
            .Allow(Region.EntityId, CRUD | Navigate)
            .Allow(Town.EntityId, CRUD | Navigate)
            .Allow(Depot.EntityId, CRUD | Navigate)
            .DenyMembers(Town.EntityId, Read, Town.Fields.Active)
            .Build(),
    ];
}
