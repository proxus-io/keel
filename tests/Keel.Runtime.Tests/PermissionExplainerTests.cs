using Keel.Runtime.Json;
using Keel.Security;
using static Keel.Security.Operations;

namespace Keel.Runtime.Tests;

/// <summary>
/// <see cref="PermissionExplainer"/>: every decision code against the sample roles (plus a few purpose-built roles), unknown roles,
/// deny-wins (also over administrative roles for capabilities), member reasons, and — differentially — that every decision equals what
/// the enforcing <see cref="EffectivePermissions"/> say.
/// </summary>
public sealed class PermissionExplainerTests
{
    private static readonly string AdjustPrice = Product.EntityId + "." + nameof(ProductActions.AdjustPrice);
    private static readonly string Activate = Product.EntityId + "." + nameof(ProductActions.Activate);

    /// <summary>Roles that exercise the codes the sample roles do not: object denies, member-only grants, explicit action allows.</summary>
    private static readonly SecurityEngine Custom = new(Registry, [.. Roles,
        RoleDefinition.Create("Except").Allow(Product.EntityId, Read).DenyObjects(Product.EntityId, Crit.Eq(Product.Fields.Name, Operand.Of("Secret")), Read).Build(),
        RoleDefinition.Create("NamesOnly").AllowMembers(Product.EntityId, Read, Product.Fields.Name).Build(),
        RoleDefinition.Create("Pricer").Allow(Product.EntityId, Read).AllowAction(AdjustPrice).Build(),
        RoleDefinition.Create("NoHistory").Administrative().DenyHistory(Product.EntityId).Build(),
    ]);

    private static PermissionExplanation Explain(string[] roles, EntityDescriptor e, ExplainOperation op, string? member = null, string? action = null,
        SecurityEngine? engine = null) =>
        PermissionExplainer.Explain(engine ?? Engine, roles, e, op, member, action is null ? null : Registry.FindAction(action));

    private static void AssertDecision(PermissionExplanation x, string result, string code, params string[] roles)
    {
        Assert.Equal(code, x.Decision.Code);
        Assert.Equal(result, x.Decision.Result);
        Assert.Equal(roles, x.Decision.Roles);
        Assert.False(string.IsNullOrWhiteSpace(x.Decision.Detail));
    }

    [Fact]
    public void PredicateOperations_TypeObjectAndDenyCodes()
    {
        AssertDecision(Explain([SampleRoles.Administrator], Product.Descriptor, ExplainOperation.Read), "allowed", "administrative", SampleRoles.Administrator);
        AssertDecision(Explain([SampleRoles.Sales], Product.Descriptor, ExplainOperation.Read), "allowed", "typeAllow", SampleRoles.Sales);
        AssertDecision(Explain([SampleRoles.Manager], Product.Descriptor, ExplainOperation.Delete), "allowed", "typeAllow", SampleRoles.Manager);
        var write = Explain([SampleRoles.Sales], Product.Descriptor, ExplainOperation.Write);
        AssertDecision(write, "conditional", "objectRules", SampleRoles.Sales);
        Assert.Equal("""{"field":"OwnerId","op":"eq","var":"currentUserId"}""", CriteriaJson.ToJson(write.Predicate!));
        AssertDecision(Explain([SampleRoles.Sales], Product.Descriptor, ExplainOperation.Delete), "denied", "noGrant");
        AssertDecision(Explain([SampleRoles.SalesRep], Product.Descriptor, ExplainOperation.Read), "conditional", "objectRules", SampleRoles.SalesRep);
        AssertDecision(Explain([SampleRoles.Viewer], SensorReading.Descriptor, ExplainOperation.Read), "denied", "typeDeny", SampleRoles.Viewer);
        AssertDecision(Explain([SampleRoles.Manager], SensorReading.Descriptor, ExplainOperation.Write), "denied", "appendOnly");
        AssertDecision(Explain(["Except"], Product.Descriptor, ExplainOperation.Read, engine: Custom), "conditional", "typeAllowExceptObjects", "Except");
        AssertDecision(Explain(["NamesOnly"], Product.Descriptor, ExplainOperation.Read, engine: Custom), "allowed", "memberOnly", "NamesOnly");
    }

    [Fact]
    public void DenyWinsAcrossRoles_AndAdministrativeWinsOverTypeRules()
    {
        // Manager allows everything by policy; Viewer's type-level deny of SensorReading Read still wins.
        AssertDecision(Explain([SampleRoles.Manager, SampleRoles.Viewer], SensorReading.Descriptor, ExplainOperation.Read), "denied", "typeDeny", SampleRoles.Viewer);
        AssertDecision(Explain([SampleRoles.Administrator, SampleRoles.Viewer], SensorReading.Descriptor, ExplainOperation.Read), "allowed", "administrative",
            SampleRoles.Administrator);
    }

    [Fact]
    public void TypeOnlyOperations_CreateAndNavigate()
    {
        AssertDecision(Explain([SampleRoles.Sales], Product.Descriptor, ExplainOperation.Create), "allowed", "typeAllow", SampleRoles.Sales);
        AssertDecision(Explain([SampleRoles.Viewer], Product.Descriptor, ExplainOperation.Create), "denied", "noGrant");
        AssertDecision(Explain([SampleRoles.Viewer], Product.Descriptor, ExplainOperation.Navigate), "allowed", "typeAllow", SampleRoles.Viewer);
        AssertDecision(Explain([SampleRoles.Sales], Warehouse.Descriptor, ExplainOperation.Navigate), "denied", "noGrant");
    }

    [Fact]
    public void Execute_ActionCodes()
    {
        AssertDecision(Explain([SampleRoles.Sales], Product.Descriptor, ExplainOperation.Execute, action: AdjustPrice), "denied", "actionDenied", SampleRoles.Sales);
        AssertDecision(Explain([SampleRoles.Administrator, SampleRoles.Sales], Product.Descriptor, ExplainOperation.Execute, action: AdjustPrice), "denied",
            "actionDenied", SampleRoles.Sales);
        AssertDecision(Explain([SampleRoles.Administrator], Product.Descriptor, ExplainOperation.Execute, action: AdjustPrice), "allowed", "administrative",
            SampleRoles.Administrator);
        AssertDecision(Explain([SampleRoles.Sales], Product.Descriptor, ExplainOperation.Execute, action: Activate), "conditional", "actionByOperation", SampleRoles.Sales);
        AssertDecision(Explain([SampleRoles.Viewer], Product.Descriptor, ExplainOperation.Execute, action: Activate), "denied", "actionByOperation");
        AssertDecision(Explain(["Pricer"], Product.Descriptor, ExplainOperation.Execute, action: AdjustPrice, engine: Custom), "allowed", "actionAllowed", "Pricer");
        Assert.Throws<ArgumentException>(() => PermissionExplainer.Explain(Engine, [SampleRoles.Sales], Product.Descriptor, ExplainOperation.Execute));
        Assert.Throws<ArgumentException>(() => PermissionExplainer.Explain(Engine, [SampleRoles.Sales], Category.Descriptor, ExplainOperation.Execute, null,
            Registry.FindAction(AdjustPrice)));
    }

    [Fact]
    public void HistoryAndExport_CapabilityCodes_DenyWinsOverAdmin()
    {
        AssertDecision(Explain([SampleRoles.Viewer], PurchaseOrder.Descriptor, ExplainOperation.History), "denied", "capabilityDenied", SampleRoles.Viewer);
        AssertDecision(Explain([SampleRoles.Administrator, SampleRoles.Viewer], PurchaseOrder.Descriptor, ExplainOperation.History), "denied", "capabilityDenied",
            SampleRoles.Viewer);
        AssertDecision(Explain(["NoHistory"], Product.Descriptor, ExplainOperation.History, engine: Custom), "denied", "capabilityDenied", "NoHistory");
        AssertDecision(Explain([SampleRoles.Viewer], Product.Descriptor, ExplainOperation.History), "allowed", "historyForReaders");
        AssertDecision(Explain([SampleRoles.Administrator], Product.Descriptor, ExplainOperation.History), "allowed", "administrative", SampleRoles.Administrator);
        AssertDecision(Explain([SampleRoles.Manager], Category.Descriptor, ExplainOperation.History), "denied", "notAudited");
        AssertDecision(Explain([SampleRoles.Viewer], Product.Descriptor, ExplainOperation.Export), "denied", "capabilityDenied", SampleRoles.Viewer);
        AssertDecision(Explain([SampleRoles.Sales], Product.Descriptor, ExplainOperation.Export), "allowed", "exportForReaders");
        AssertDecision(Explain([SampleRoles.Manager], SensorReading.Descriptor, ExplainOperation.Export), "denied", "notSupported");
        AssertDecision(Explain([SampleRoles.Sales], Device.Descriptor, ExplainOperation.Export), "denied", "noGrant");
    }

    [Fact]
    public void Members_Reasons()
    {
        var cost = Explain([SampleRoles.Sales], Product.Descriptor, ExplainOperation.Read, Product.Fields.Cost).Member!;
        Assert.Equal((false, true), (cost.Readable, cost.Writable));
        Assert.Equal(["memberDeny:Sales"], cost.Reasons);
        var notes = Explain([SampleRoles.SalesRep], Product.Descriptor, ExplainOperation.Read, Product.Fields.SupplierNotes).Member!;
        Assert.Equal(["memberDeny:SalesRep"], notes.Reasons);
        Assert.Equal(["keyNeverWritable"], Explain([SampleRoles.Administrator], Product.Descriptor, ExplainOperation.Write, Product.Fields.Id).Member!.Reasons);
        Assert.Equal(["readOnlyMember"], Explain([SampleRoles.Administrator], Product.Descriptor, ExplainOperation.Write, Product.Fields.UpdatedAt).Member!.Reasons);
        Assert.Equal(["typeNotWritable"], Explain([SampleRoles.Viewer], Product.Descriptor, ExplainOperation.Write, Product.Fields.Name).Member!.Reasons);
        Assert.Equal(["typeNotReadable", "typeNotWritable"],
            Explain([SampleRoles.Sales], Device.Descriptor, ExplainOperation.Read, Device.Descriptor.Members[1].Name).Member!.Reasons);
        var status = Explain([SampleRoles.Sales], PurchaseOrder.Descriptor, ExplainOperation.Write, PurchaseOrder.Fields.Status).Member!;
        Assert.True(status.Readable);
        Assert.False(status.Writable);
        Assert.Equal(["stateMachineMember"], status.Reasons);
        var price = Explain(["NamesOnly"], Product.Descriptor, ExplainOperation.Read, Product.Fields.Price, engine: Custom).Member!;
        Assert.Equal(["notInMemberAllowList", "typeNotWritable"], price.Reasons);
        Assert.Empty(Explain([SampleRoles.Manager], Product.Descriptor, ExplainOperation.Read, Product.Fields.Cost).Member!.Reasons);
        var lineTotal = Explain([SampleRoles.Manager], PurchaseOrderLine.Descriptor, ExplainOperation.Read, "LineTotal").Member!;
        Assert.Equal((true, false), (lineTotal.Readable, lineTotal.Writable));
        Assert.Equal(["calculatedMember"], lineTotal.Reasons);
        Assert.Equal(["calculatedMember", "typeNotReadable"],
            Explain([SampleRoles.TelemetryOperator], PurchaseOrderLine.Descriptor, ExplainOperation.Read, "LineTotal").Member!.Reasons);
        Assert.Throws<ArgumentException>(() => Explain([SampleRoles.Manager], Product.Descriptor, ExplainOperation.Read, "Nope"));
    }

    [Fact]
    public void Roles_KnownUnknownAndContributions()
    {
        var x = Explain([SampleRoles.Viewer, "Ghost", SampleRoles.Sales, SampleRoles.Sales], Product.Descriptor, ExplainOperation.Read, action: null);
        Assert.Equal([SampleRoles.Sales, SampleRoles.Viewer], x.KnownRoles);
        Assert.Equal(["Ghost"], x.UnknownRoles);
        Assert.False(x.Administrative);
        var sales = x.Contributions.Single(c => c.Role == SampleRoles.Sales);
        Assert.Equal(PermissionPolicy.DenyAllByDefault, sales.Policy);
        Assert.Equal(Read | Navigate | Create, sales.TypeAllow);
        Assert.Equal(0, Assert.Single(sales.ObjectRules).Index);
        Assert.True(Assert.Single(sales.MemberRules).Deny);
        Assert.Null(sales.ActionAllowed);
        var viewer = x.Contributions.Single(c => c.Role == SampleRoles.Viewer);
        Assert.Equal(Read | Navigate, viewer.PolicyGrants);
        var ghostOnly = Explain(["Ghost"], Product.Descriptor, ExplainOperation.Read);
        AssertDecision(ghostOnly, "denied", "noGrant");
        Assert.Empty(ghostOnly.Contributions);
    }

    [Fact]
    public void EveryDecision_EqualsEnforcement()
    {
        var ops = Enum.GetValues<ExplainOperation>().Where(o => o != ExplainOperation.Execute).ToList();
        foreach (var engine in new[] { Engine, Custom })
            foreach (var role in engine.RoleNames)
            {
                var effective = engine.For([role]);
                foreach (var entity in Registry.Entities)
                {
                    var p = effective.For(entity);
                    foreach (var op in ops)
                    {
                        var x = PermissionExplainer.Explain(engine, [role], entity, op);
                        var enforced = op switch
                        {
                            ExplainOperation.Read => p.CanRead,
                            ExplainOperation.Write => p.CanWrite && entity.Kind == EntityKind.Entity,
                            ExplainOperation.Create => p.CanCreate,
                            ExplainOperation.Delete => p.CanDelete && entity.Kind == EntityKind.Entity,
                            ExplainOperation.Navigate => p.CanNavigate,
                            ExplainOperation.History => effective.CanReadHistory(entity),
                            _ => effective.CanExport(entity),
                        };
                        Assert.True(enforced == (x.Decision.Result != PermissionExplainer.Denied), $"{role} {entity.Id} {op}: {x.Decision.Code}");
                    }
                    foreach (var action in Registry.ActionsOf(entity.Id))
                    {
                        var x = PermissionExplainer.Explain(engine, [role], entity, ExplainOperation.Execute, null, action);
                        Assert.True(effective.CanExecute(action) == (x.Decision.Result != PermissionExplainer.Denied), $"{role} {action.Id}: {x.Decision.Code}");
                    }
                    foreach (var c in entity.Calculated)
                        Assert.Equal(p.CanReadCalculated(c), PermissionExplainer.Explain(engine, [role], entity, ExplainOperation.Read, c.Name).Member!.Readable);
                    foreach (var m in entity.Members)
                    {
                        var member = PermissionExplainer.Explain(engine, [role], entity, ExplainOperation.Read, m.Name).Member!;
                        Assert.Equal(p.CanReadMember(m.Index), member.Readable);
                        Assert.True(member.Readable && member.Writable || member.Reasons.Count > 0, $"{role} {entity.Id}.{m.Name}: no reason");
                    }
                }
            }
    }
}
