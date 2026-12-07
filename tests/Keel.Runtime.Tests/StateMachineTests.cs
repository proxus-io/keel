using Keel.Logic;
using Keel.Runtime.Data;
using Keel.Runtime.I18n;
using Keel.Runtime.Json;
using Keel.Runtime.Logic;
using Keel.Security;
using static Keel.Security.Operations;

namespace Keel.Runtime.Tests;

/// <summary>State machine declaration, registry composition, ownership of the state member and startup rules.</summary>
public sealed class StateMachineTests
{
    private const string MachineId = "Inventory.PurchaseOrder.StateMachine.Status";
    private static readonly EntityDescriptor Po = PurchaseOrder.Descriptor;
    private static readonly int StatusIndex = Po.FindMember(PurchaseOrder.Fields.Status)!.Index;

    private static StateMachineDescriptor Machine => Registry.StateMachinesOf(Po.Id).Single();

    private static ModelRegistry With(params IEntityStateMachine[] machines) => new([.. Registry.Modules, new Probe(machines)]);

    [Fact]
    public void Sample_Machine_BuildsDescriptorsAndActions()
    {
        var m = Machine;
        Assert.Equal((MachineId, "Status", "Status", StatusIndex, 0L), (m.Id, m.Name, m.Member, m.MemberIndex, m.Initial));
        Assert.Same(m, Registry.StateMachineOf(Po.Id, StatusIndex));
        Assert.Null(Registry.StateMachineOf(Po.Id, Po.FindMember("Number")!.Index));
        Assert.Equal(["Draft:gray:False", "Ordered:blue:False", "Received:teal:False", "Cancelled:red:True", "Closed:green:True"],
            m.States.Select(s => $"{s.Name}:{s.Color}:{s.Final}"));
        Assert.Equal(["Order", "Receive", "Close", "Cancel", "Reopen"], m.Transitions.Select(t => t.Name));
        Assert.All(m.Transitions, t => Assert.Same(m, t.Machine));

        var cancel = Registry.FindAction(MachineId + ".Cancel")!;
        Assert.Same(m.Transitions[3], cancel.Transition);
        Assert.Equal((Selection.Multiple, ActionKind.Simple, Write, "Cancel", 3), (cancel.Selection, cancel.Kind, cancel.RequiredOperation, cancel.Caption, cancel.Order));
        Assert.True(cancel.Transition!.RequireReason);
        Assert.Equal([0L, 1L], cancel.Transition.From);
        Assert.Equal(3L, cancel.Transition.To);
        Assert.Equal("""{"field":"Status","op":"in","values":[0,1]}""", CriteriaJson.ToJson(cancel.TargetCriteriaNode!));
        var order = Registry.FindAction(MachineId + ".Order")!;
        Assert.Equal("""{"and":[{"field":"Status","op":"in","values":[0]},{"collection":"Lines","op":"count","compare":"gt","value":0}]}""",
            CriteriaJson.ToJson(order.TargetCriteriaNode!));
        Assert.True(order.HasTargetCriteria);
        Assert.Null(order.TargetCriteria);
        // Transitions are ordinary actions of the entity.
        Assert.Contains(order, Registry.ActionsOf(Po.Id));
        Assert.Equal("Put On Hold", ((IEntityStateMachine)new WordsMachine()).Build(Product.Descriptor).Actions[0].Caption);
    }

    [Fact]
    public void ShapeErrors_AreReportedTogether()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => With(new BadMachine()));
        foreach (var expected in new[]
                 {
                     "transition name 'bad name' must match", "transition 'Twice' is declared twice", "transition 'Empty' has no source state",
                     "transition 'Loop' leads from 'Draft' to itself", "state 'Draft' is declared twice",
                 })
            Assert.Contains(expected, ex.Message);
        Assert.Contains("not a non-nullable enum", Assert.Throws<InvalidOperationException>(() => With(new StringMemberMachine())).Message);
        Assert.Contains("unknown member 'Nope'", Assert.Throws<InvalidOperationException>(() => With(new UnknownMemberMachine())).Message);
        Assert.Contains("has 2 state machines", Assert.Throws<InvalidOperationException>(() => With(new SecondMachine())).Message);
    }

    [Fact]
    public void StateMember_IsOwned_ForEveryRole()
    {
        foreach (var role in new[] { SampleRoles.Administrator, SampleRoles.Manager, SampleRoles.Sales })
        {
            var p = As(Po, role);
            Assert.True(p.IsStateMember(StatusIndex));
            Assert.False(p.CanWriteMember(StatusIndex), role);
            Assert.False(p.CanCreateMember(StatusIndex), role);
            Assert.True(p.CanReadMember(StatusIndex));
            Assert.True(p.CanWriteMember(PurchaseOrder.Fields.Note), role);
            Assert.False(p.IsStateMember(Po.FindMember(PurchaseOrder.Fields.Note)!.Index));
        }
        // Trusted server code (system sessions, seeding) may still set it.
        var system = SystemPermissions.For(Registry).For(Po);
        Assert.True(system.CanWriteMember(StatusIndex));
        Assert.True(system.CanCreateMember(StatusIndex));
    }

    [Fact]
    public void AllowSetState_DirectEdit_AndDenyWins()
    {
        var setter = RoleDefinition.Create("Setter", PermissionPolicy.AllowAllByDefault).AllowSetState(Po.Id).Build();
        var adminSetter = RoleDefinition.Create("AdminSetter").Administrative().AllowSetState(Po.Id).Build();
        var denier = RoleDefinition.Create("Denier", PermissionPolicy.AllowAllByDefault).DenySetState(Po.Id).Build();
        var engine = new SecurityEngine(Registry, [.. Roles, setter, adminSetter, denier]);
        Assert.True(engine.For(["Setter"]).For(Po).CanWriteMember(StatusIndex));
        Assert.True(engine.For(["Setter"]).For(Po).CanCreateMember(StatusIndex));
        Assert.True(engine.For(["AdminSetter"]).For(Po).CanWriteMember(StatusIndex));
        Assert.False(engine.For(["Setter", "Denier"]).For(Po).CanWriteMember(StatusIndex));
        Assert.False(engine.For(["AdminSetter", "Denier"]).For(Po).CanWriteMember(StatusIndex));

        // DirectEdit(Administrators): administrative roles may set the state directly, others may not, a deny still wins.
        var registry = With(new ProductDirectEdit());
        var status = Product.Descriptor.FindMember(Product.Fields.Status)!.Index;
        var e2 = new SecurityEngine(registry, [.. Roles, RoleDefinition.Create("Denier").DenySetState(Product.EntityId).Build()]);
        Assert.True(e2.For([SampleRoles.Administrator]).For(Product.Descriptor).CanWriteMember(status));
        Assert.False(e2.For([SampleRoles.Manager]).For(Product.Descriptor).CanWriteMember(status));
        Assert.False(e2.For([SampleRoles.Administrator, "Denier"]).For(Product.Descriptor).CanWriteMember(status));
        // $setState is a known capability; an unknown entity is not.
        Assert.Throws<InvalidOperationException>(() =>
            new SecurityEngine(Registry, [RoleDefinition.Create("X").AllowSetState("Inventory.Nope").Build()]));
    }

    [Fact]
    public void BodyReader_RejectsTheStateMember()
    {
        var admin = Admin(Po);
        var ex = Assert.Throws<KeelForbiddenException>(() => EntityBodyReader.Read("""{"Status":"Ordered"}""", Po, admin, BodyMode.Update));
        Assert.Equal(MessageCodes.StateMember, ex.Code);
        Assert.Equal("'Status' changes through its transitions only.", ex.Message);
        var create = """{"SupplierId":"44444444-4444-4444-4444-444444444444","Status":"Draft"}""";
        Assert.Equal(MessageCodes.StateMember,
            Assert.Throws<KeelForbiddenException>(() => EntityBodyReader.Read(create, Po, As(Po, SampleRoles.Sales), BodyMode.Create)).Code);
        // Absent on create: not defaulted by the body (the session sets the initial state).
        var body = EntityBodyReader.Read("""{"SupplierId":"44444444-4444-4444-4444-444444444444","OrderDate":"2026-12-05"}""", Po, admin, BodyMode.Create);
        Assert.False(body.IsPresent("Status"));
    }

    [Fact]
    public void Rules_ValidateGuards_AndWarnAboutUnreadableGuardFields()
    {
        StateMachineRules.Validate(Registry);
        Assert.Empty(StateMachineRules.UnreadableGuardFields(Engine));
        var bad = With(new UnknownFieldGuard());
        Assert.Contains("invalid guard", Assert.Throws<InvalidOperationException>(() => StateMachineRules.Validate(bad)).Message);

        // Sales may run the transition (it writes own products) but cannot read Cost: the guard leaks one bit via $actions.
        var registry = With(new CostGuard());
        StateMachineRules.Validate(registry);
        var issues = StateMachineRules.UnreadableGuardFields(new SecurityEngine(registry, Roles));
        Assert.Contains(issues, i => i.Role == SampleRoles.Sales && i.Transition == "Inventory.Product.StateMachine.Status.Activate");
        Assert.DoesNotContain(issues, i => i.Role == SampleRoles.Manager);
    }

    // ----------------------------------------------------------------- probes

    internal sealed class Probe(IEntityStateMachine[] machines) : Keel.Modules.KeelModuleManifest
    {
        public override string Name => "Probe";
        public override IReadOnlyList<EntityDescriptor> Entities => [];
        public override IReadOnlyList<IEntityStateMachine> StateMachines => machines;
    }

    internal sealed class WordsMachine : EntityStateMachine<Product, ProductStatus>
    {
        public override void Configure(StateMachineBuilder<Product, ProductStatus> sm) => sm
            .Member(Product.Fields.Status, p => p.Status, (p, s) => p.Status = s)
            .Transition("PutOnHold", ProductStatus.Draft, ProductStatus.Active);
    }

    internal sealed class BadMachine : EntityStateMachine<PurchaseOrder, PurchaseOrderStatus>
    {
        public override string? Name => "Other";
        public override void Configure(StateMachineBuilder<PurchaseOrder, PurchaseOrderStatus> sm) => sm
            .Member(PurchaseOrder.Fields.Status, o => o.Status, (o, s) => o.Status = s)
            .State(PurchaseOrderStatus.Draft).State(PurchaseOrderStatus.Draft)
            .Transition("bad name", PurchaseOrderStatus.Draft, PurchaseOrderStatus.Ordered)
            .Transition("Twice", PurchaseOrderStatus.Draft, PurchaseOrderStatus.Ordered)
            .Transition("Twice", PurchaseOrderStatus.Ordered, PurchaseOrderStatus.Received)
            .Transition("Empty", [], PurchaseOrderStatus.Received)
            .Transition("Loop", PurchaseOrderStatus.Draft, PurchaseOrderStatus.Draft);
    }

    internal sealed class StringMemberMachine : EntityStateMachine<PurchaseOrder, PurchaseOrderStatus>
    {
        public override void Configure(StateMachineBuilder<PurchaseOrder, PurchaseOrderStatus> sm) =>
            sm.Member(PurchaseOrder.Fields.Number, o => o.Status, (o, s) => o.Status = s);
    }

    internal sealed class UnknownMemberMachine : EntityStateMachine<PurchaseOrder, PurchaseOrderStatus>
    {
        public override void Configure(StateMachineBuilder<PurchaseOrder, PurchaseOrderStatus> sm) =>
            sm.Member("Nope", o => o.Status, (o, s) => o.Status = s);
    }

    internal sealed class SecondMachine : EntityStateMachine<PurchaseOrder, PurchaseOrderStatus>
    {
        public override string? Name => "Second";
        public override void Configure(StateMachineBuilder<PurchaseOrder, PurchaseOrderStatus> sm) => sm
            .Member(PurchaseOrder.Fields.Status, o => o.Status, (o, s) => o.Status = s)
            .Transition("Go", PurchaseOrderStatus.Draft, PurchaseOrderStatus.Ordered);
    }

    internal sealed class ProductDirectEdit : EntityStateMachine<Product, ProductStatus>
    {
        public override void Configure(StateMachineBuilder<Product, ProductStatus> sm) => sm
            .Member(Product.Fields.Status, p => p.Status, (p, s) => p.Status = s)
            .DirectEdit(StateDirectEdit.Administrators)
            .Transition("Activate", ProductStatus.Draft, ProductStatus.Active);
    }

    internal sealed class UnknownFieldGuard : EntityStateMachine<Product, ProductStatus>
    {
        public override void Configure(StateMachineBuilder<Product, ProductStatus> sm) => sm
            .Member(Product.Fields.Status, p => p.Status, (p, s) => p.Status = s)
            .Transition("Activate", ProductStatus.Draft, ProductStatus.Active, t => t.When(Crit.Eq("Nope", Operand.Of(1))));
    }

    internal sealed class CostGuard : EntityStateMachine<Product, ProductStatus>
    {
        public override void Configure(StateMachineBuilder<Product, ProductStatus> sm) => sm
            .Member(Product.Fields.Status, p => p.Status, (p, s) => p.Status = s)
            .Transition("Activate", ProductStatus.Draft, ProductStatus.Active, t => t.When(Crit.Gt(Product.Fields.Cost, Operand.Of(0))));
    }
}
