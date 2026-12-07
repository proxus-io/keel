using Microsoft.CodeAnalysis;

namespace Keel.Generators.Tests;

/// <summary>Every KEEL0xx rule fires on a minimal invalid model (and the generator emits nothing for it).</summary>
public sealed class DiagnosticTests
{
    private const string Module = """[assembly: Keel.KeelModule("Test")]""";

    public static TheoryData<string, string> EntityCases => new()
    {
        { "KEEL001", "[Entity] public class A { public Guid Id { get; set; } }" },
        { "KEEL002", "[Entity] public partial class A { public Guid Id { get; set; } public float Ratio { get; set; } }" },
        { "KEEL002", "public enum Small : byte { X } [Entity] public partial class A { public Guid Id { get; set; } public Small S { get; set; } }" },
        { "KEEL003", "[Entity] public partial class A { public string Name { get; set; } = \"\"; }" },
        { "KEEL003", "[Entity] public partial class A { public int Id { get; set; } }" },
        { "KEEL004", "[Entity] public partial class B { public Guid Id { get; set; } } [Entity] public partial class A { public Guid Id { get; set; } [Reference<B>] public int BId { get; set; } }" },
        { "KEEL022", "[Entity, Collection<C>(\"Nope\")] public partial class P { public Guid Id { get; set; } } [Entity] public partial class C { public Guid Id { get; set; } }" },
        { "KEEL022", "[Entity, Collection<C>(nameof(C.Qty))] public partial class P { public Guid Id { get; set; } } [Entity] public partial class C { public Guid Id { get; set; } public int Qty { get; set; } }" },
        { "KEEL022", "[Entity] public partial class O { public Guid Id { get; set; } } [Entity, Collection<C>(nameof(C.OId))] public partial class P { public Guid Id { get; set; } } [Entity] public partial class C { public Guid Id { get; set; } [Reference<O>] public Guid OId { get; set; } }" },
        { "KEEL022", "[Entity, Collection<C>(nameof(C.PId)), Collection<C>(nameof(C.PId), Name = \"Again\")] public partial class P { public Guid Id { get; set; } } [Entity] public partial class C { public Guid Id { get; set; } [Reference<P>] public Guid PId { get; set; } }" },
        { "KEEL022", "[Entity, Collection<C>(nameof(C.PId), Aggregated = true)] public partial class P { public Guid Id { get; set; } } [Entity] public partial class C { public Guid Id { get; set; } [Reference<P>] public Guid PId { get; set; } }" },
        { "KEEL022", "[Entity, Collection<T>(\"PId\")] public partial class P { public Guid Id { get; set; } } [Telemetry(\"At\")] public partial class T { public DateTimeOffset At { get; set; } public Guid PId { get; set; } }" },
        { "KEEL022", "[Entity, ManyToMany<N>] public partial class P { public Guid Id { get; set; } } public class N { public Guid Id { get; set; } }" },
        { "KEEL022", "[Entity, ManyToMany<P>(Name = \"Name\")] public partial class P { public Guid Id { get; set; } public string Name { get; set; } = \"\"; }" },
        { "KEEL022", "[Entity, ManyToMany<P>(Name = \"Bad Name\")] public partial class P { public Guid Id { get; set; } }" },
        { "KEEL023", "[Entity] public partial class P { public Guid Id { get; set; } } [Entity] public partial class C { public Guid Id { get; set; } [Reference<P>(OnDelete = DeleteBehavior.SetNull)] public Guid PId { get; set; } }" },
        { "KEEL005", "[Telemetry(\"Missing\")] public partial class T { public DateTimeOffset At { get; set; } }" },
        { "KEEL005", "[Telemetry(\"At\")] public partial class T { public DateTimeOffset? At { get; set; } }" },
        { "KEEL005", "[Telemetry(\"At\")] public partial class T { public string At { get; set; } = \"\"; }" },
        { "KEEL006", "[Entity] public partial class A { public Guid Id { get; set; } [Member(Column = \"Bad-Name\")] public string X { get; set; } = \"\"; }" },
        { "KEEL006", "[Entity(Table = \"1table\")] public partial class A { public Guid Id { get; set; } }" },
        { "KEEL006", "[Entity(Schema = \"Sales\")] public partial class A { public Guid Id { get; set; } }" },
        { "KEEL008", "[Entity] public partial class A { public Guid Id { get; set; } public string Name { get; set; } = \"\"; [Member(Column = \"name\")] public string Other { get; set; } = \"\"; }" },
        { "KEEL008", "[Entity] public partial class A { public Guid Id { get; set; } public Guid TenantId { get; set; } }" },
        { "KEEL009", "public class NotEntity { } [Entity] public partial class A { public Guid Id { get; set; } [Reference<NotEntity>] public Guid NId { get; set; } }" },
        // Telemetry lives in ClickHouse: a reference would make every default telemetry query JOIN a PostgreSQL-only table.
        { "KEEL009", "[Entity] public partial class Device { public Guid Id { get; set; } } [Telemetry(\"At\")] public partial class T { public DateTimeOffset At { get; set; } [Reference<Device>] public Guid DeviceId { get; set; } }" },
        { "KEEL010", "public class R { [KeelRoles] public IEnumerable<Keel.Security.RoleDefinition> Roles() => []; }" },
        { "KEEL010", "public static class R { [KeelRoles] public static int Roles() => 0; }" },
        { "KEEL010", "public static class R { [KeelRoles] private static IEnumerable<Keel.Security.RoleDefinition> Roles() => []; }" },
        { "KEEL011", "[Entity(DisplayMember = \"Nope\")] public partial class A { public Guid Id { get; set; } }" },
        { "KEEL011", "[Telemetry(\"At\", OrderBy = [\"Nope\"])] public partial class T { public DateTimeOffset At { get; set; } }" },
        { "KEEL014", "public partial class Outer { [Entity] public partial class A { public Guid Id { get; set; } } }" },
        { "KEEL014", "[Entity, Telemetry(\"At\")] public partial class A { public Guid Id { get; set; } public DateTimeOffset At { get; set; } }" },
        { "KEEL014", "[Entity] public abstract partial class A { public Guid Id { get; set; } }" },
        // Inherited members are never dropped silently: a model class may derive only from object or [EntityBase] classes.
        { "KEEL024", "public abstract class Base { public string Code { get; set; } = \"\"; } [Entity] public partial class A : Base { public Guid Id { get; set; } }" },
        { "KEEL024", "[EntityBase] public abstract class Mid : Plain { } public class Plain { } [Entity] public partial class A : Mid { public Guid Id { get; set; } }" },
        { "KEEL024", "[Entity] public partial class B { public Guid Id { get; set; } } [Entity] public partial class A : B { public int Qty { get; set; } }" },
        { "KEEL024", "public class Plain { } [Telemetry(\"At\")] public partial class T : Plain { public DateTimeOffset At { get; set; } }" },
        { "KEEL024", "[EntityBase] public abstract class Base { public Guid Id { get; set; } public int Rev { get; private set; } } [Entity] public partial class A : Base { }" },
        { "KEEL014", "[Entity, EntityBase] public partial class A { public Guid Id { get; set; } }" },
        { "KEEL003", "[EntityBase] public abstract class Base { public Guid? Id { get; set; } } [Entity] public partial class A : Base { }" },
        { "KEEL027", "[Audited, Telemetry(\"At\")] public partial class T { public DateTimeOffset At { get; set; } public double V { get; set; } }" },
        { "KEEL027", "[Entity] public partial class A { [Sensitive] public Guid Id { get; set; } }" },
        { "KEEL027", "[Entity(DisplayMember = nameof(Name))] public partial class A { public Guid Id { get; set; } [Sensitive] public string Name { get; set; } = \"\"; }" },
        { "KEEL027", "[Entity] public partial class B { public Guid Id { get; set; } } [Entity] public partial class A { public Guid Id { get; set; } [Sensitive, Reference<B>] public Guid BId { get; set; } }" },
        { "KEEL008", "[EntityBase] public abstract class Base { public Guid Id { get; set; } public string Name { get; set; } = \"\"; } [Entity] public partial class A : Base { [Member(Column = \"name\")] public string Other { get; set; } = \"\"; }" },
        { "KEEL030", "[Entity] public partial class A { public Guid Id { get; set; } [File] public string? Doc { get; set; } }" },
        { "KEEL039", "[Entity] public partial class A { public Guid Id { get; set; } [UserReference] public string? Owner { get; set; } }" },
        { "KEEL039", "[Entity] public partial class A { [UserReference] public Guid Id { get; set; } }" },
        { "KEEL039", "[Entity] public partial class B { public Guid Id { get; set; } } [Entity] public partial class A { public Guid Id { get; set; } [UserReference, Reference<B>] public Guid? BId { get; set; } }" },
        { "KEEL040", "[Entity] public partial class A { public Guid Id { get; set; } [Member(Format = \"percent\")] public string Name { get; set; } = \"\"; }" },
        { "KEEL078", "[Entity] public partial class A { public Guid Id { get; set; } [Currency(\"Code\")] public decimal Amount { get; set; } }" },
        { "KEEL079", "[Entity] public partial class A { public Guid Id { get; set; } public string? Code { get; set; } [Currency(nameof(Code))] public string? Amount { get; set; } }" },
        { "KEEL080", "[Entity] public partial class A { public Guid Id { get; set; } [Member(ConvertUnits = true)] public double T { get; set; } }" },
        { "KEEL030", "[Entity] public partial class B { public Guid Id { get; set; } } [Entity] public partial class A { public Guid Id { get; set; } [File, Reference<B>] public Guid? BId { get; set; } }" },
        { "KEEL030", "[Entity] public partial class A { [File] public Guid Id { get; set; } }" },
        { "KEEL030", "[Entity(DisplayMember = nameof(Doc))] public partial class A { public Guid Id { get; set; } [File] public Guid Doc { get; set; } }" },
        { "KEEL030", "[Entity] public partial class A { public Guid Id { get; set; } [File(MaxBytes = -1)] public Guid? Doc { get; set; } }" },
        { "KEEL030", "[Entity] public partial class A { public Guid Id { get; set; } [File(Accept = \"pdf\")] public Guid? Doc { get; set; } }" },
        { "KEEL030", "[Entity] public partial class A { public Guid Id { get; set; } [File(Accept = \"image/png;image/svg+xml\")] public Guid? Doc { get; set; } }" },
        { "KEEL030", "[Telemetry(\"At\")] public partial class T { public DateTimeOffset At { get; set; } [File] public Guid? Doc { get; set; } }" },
    };

    private const string A = "[Entity] public partial class A { public Guid Id { get; set; } public int Qty { get; set; } } ";

    /// <summary>Entity logic, actions, parameters objects, calculated members, unique keys and criteria (KEEL016–021).</summary>
    public static TheoryData<string, string> LogicCases => new()
    {
        { "KEEL016", A + "public sealed class L : EntityLogic<A> { public L(int x) { } }" },
        { "KEEL016", A + "public abstract class L : EntityLogic<A> { }" },
        { "KEEL016", A + "public sealed class L<X> : EntityLogic<A> { }" },
        { "KEEL016", "public class Plain : Keel.IKeelEntity<Plain> { } public sealed class L : EntityLogic<Plain> { }" },
        { "KEEL017", A + "public sealed class X : EntityActions<A> { [Action] public static ValueTask Go(ActionContext<A> c) => default; }" },
        { "KEEL017", A + "public sealed class X : EntityActions<A> { [Action] public void Go(ActionContext<A> c) { } }" },
        { "KEEL017", A + "public sealed class X : EntityActions<A> { [Action] public ValueTask Go(int c) => default; }" },
        { "KEEL017", A + "public sealed class X : EntityActions<A> { [Action] public ValueTask Go(ActionContext<A> c, string s) => default; }" },
        { "KEEL017", A + "public sealed class X : EntityActions<A> { [Action] public ValueTask Go(ActionContext<A> c, int n) => default; }" },
        { "KEEL017", A + "public sealed class X : EntityActions<A> { [Action(Choices = [\"a\"])] public ValueTask Go(ActionContext<A> c) => default; }" },
        { "KEEL017", A + "public sealed class X : EntityActions<A> { [Action(RequiredOperation = Operations.Delete)] public ValueTask Go(ActionContext<A> c) => default; }" },
        { "KEEL017", A + "public sealed class X : EntityActions<A> { [Action(Selection = Selection.None, TargetCriteria = \"{}\")] public ValueTask Go(ActionContext<A> c) => default; }" },
        { "KEEL017", A + "public class Y { [Action] public ValueTask Go() => default; }" },
        { "KEEL018", "[ParametersObject] public partial class P { }" },
        { "KEEL018", "[ParametersObject, Entity] public partial class P { public Guid Id { get; set; } }" },
        { "KEEL018", A + "[ParametersObject] public partial class P { [Reference<A>] public Guid AId { get; set; } }" },
        { "KEEL019", "[Entity] public partial class A { public Guid Id { get; set; } public int Qty { get; set; } [Calculated] public int Twice => Qty * 2; }" },
        { "KEEL019", "[Entity] public partial class A { public Guid Id { get; set; } public int Qty { get; set; } [Calculated(\"Nope\")] public int Twice => Qty * 2; }" },
        { "KEEL019", "[Entity] public partial class A { public Guid Id { get; set; } public int Qty { get; set; } [Calculated(\"Qty\")] public int Twice { get; set; } }" },
        { "KEEL020", "[Entity] public partial class A { public Guid Id { get; set; } [Unique] public System.Text.Json.JsonElement J { get; set; } }" },
        { "KEEL020", "[Entity] public partial class A { public Guid Id { get; set; } [Unique(Group = \"bad name\")] public int Qty { get; set; } }" },
        { "KEEL021", "[Entity, RuleCriteria(\"\"\"{\"field\":\"Nope\",\"op\":\"eq\",\"value\":1}\"\"\", Message = \"m\")] public partial class A { public Guid Id { get; set; } }" },
        { "KEEL021", "[Entity, RuleCriteria(\"not json\", Message = \"m\")] public partial class A { public Guid Id { get; set; } }" },
        { "KEEL021", A + "public sealed class X : EntityActions<A> { [Action(TargetCriteria = \"\"\"{\"field\":\"Nope\",\"op\":\"eq\",\"value\":1}\"\"\")] public ValueTask Go(ActionContext<A> c) => default; }" },
    };

    private const string T = "public partial class A { public Guid Id { get; set; } public int Qty { get; set; } public string Note { get; set; } = \"\"; } ";

    /// <summary>Appearance rules (KEEL025) and entity views classes (KEEL026).</summary>
    public static TheoryData<string, string> ViewCases => new()
    {
        { "KEEL025", "[Entity, Appearance(\"X\", Criteria = \"not json\", Bold = true)] " + T },
        { "KEEL025", "[Entity, Appearance(\"X\", Criteria = \"\"\"{\"field\":\"Cat.Name\",\"op\":\"eq\",\"value\":1}\"\"\", Bold = true)] " + T },
        { "KEEL025", "[Entity, Appearance(\"X\", TargetItems = \"Nope\", Bold = true)] " + T },
        { "KEEL025", "[Entity, Appearance(\"X\", BackColor = \"Red!\")] " + T },
        { "KEEL025", "[Entity, Appearance(\"X\")] " + T },
        { "KEEL025", "[Entity, Appearance(\"X\", Bold = true), Appearance(\"X\", Italic = true)] " + T },
        { "KEEL025", "[Entity, Appearance(\"not valid\", Bold = true)] " + T },
        { "KEEL026", "[Entity] " + T + "public abstract class V : EntityViews<A> { }" },
        { "KEEL026", "[Entity] " + T + "public sealed class V<X> : EntityViews<A> { public override void Configure(ViewsBuilder v) { } }" },
        { "KEEL026", "[Entity] " + T + "public sealed class V : EntityViews<A> { public V(int x) { } public override void Configure(ViewsBuilder v) { } }" },
    };

    /// <summary>State machine classes (KEEL031).</summary>
    public static TheoryData<string, string> StateMachineCases => new()
    {
        { "KEEL031", "[Entity] " + T + "public enum S { A, B } public abstract class M : EntityStateMachine<A, S> { }" },
        { "KEEL031", "[Entity] " + T + "public enum S { A, B } public sealed class M<X> : EntityStateMachine<A, S> { public override void Configure(StateMachineBuilder<A, S> m) { } }" },
        { "KEEL031", "[Entity] " + T + "public enum S { A, B } public sealed class M : EntityStateMachine<A, S> { public M(int x) { } public override void Configure(StateMachineBuilder<A, S> m) { } }" },
        { "KEEL031", "[Entity] " + T + "public enum S { A, B } public static class Outer { private sealed class M : EntityStateMachine<A, S> { public override void Configure(StateMachineBuilder<A, S> m) { } } }" },
        { "KEEL031", T + "public enum S { A, B } public sealed class M : EntityStateMachine<A, S> { public override void Configure(StateMachineBuilder<A, S> m) { } }" },
    };

    [Theory]
    [MemberData(nameof(StateMachineCases))]
    public void ReportsStateMachines(string id, string source) => Reports(id, "using Keel.Logic;\n" + source);

    [Theory]
    [MemberData(nameof(ViewCases))]
    public void ReportsViews(string id, string source) => Reports(id, "using Keel.Views;\n" + source);

    [Theory]
    [MemberData(nameof(LogicCases))]
    public void ReportsLogic(string id, string source) =>
        Reports(id, "using System.Threading.Tasks;\nusing Keel.Logic;\nusing Keel.Security;\n" + source);

    [Fact]
    public void ValidLogic_HasNoDiagnostics()
    {
        var run = GeneratorHarness.Run(GeneratorHarness.Compile(TestSources.InventoryModule, TestSources.Category, TestSources.Order,
            TestSources.Logic));
        run.AssertNoErrors();
        Assert.Empty(run.GeneratorDiagnostics);
    }

    [Theory]
    [MemberData(nameof(EntityCases))]
    public void Reports(string id, string source)
    {
        var run = GeneratorHarness.Run(GeneratorHarness.Compile(Module, "using Keel;\n" + source));
        var ids = run.GeneratorDiagnostics.Select(d => d.Id).ToList();
        Assert.Contains(id, ids);
        Assert.All(run.GeneratorDiagnostics.Where(d => d.Id == id), d =>
        {
            Assert.Equal(DiagnosticSeverity.Error, d.Severity);
            Assert.NotEqual(Location.None, d.Location);
        });
    }

    [Fact]
    public void EntityBase_AcrossAssemblies_MapsInheritedMembers()
    {
        // The base (and the entity its reference targets) live in another module assembly; the reference keeps that module.
        var core = GeneratorHarness.EmitModule("Mod.Core", null, """[assembly: Keel.KeelModule("Core")]""",
            "using Keel; namespace Core; [Entity] public partial class Site { public Guid Id { get; set; } } "
            + "[EntityBase] public abstract class Located { public Guid Id { get; set; } [Reference<Site>] public Guid SiteId { get; set; } }");
        var run = GeneratorHarness.Run(GeneratorHarness.CompileAs("Mod.Plant", [core], """[assembly: Keel.KeelModule("Plant")]""",
            "using Keel; namespace Plant; [Entity] public partial class Pump : Core.Located { public string Name { get; set; } = \"\"; }"));
        run.AssertNoErrors();
        Assert.Empty(run.GeneratorDiagnostics);
        var pump = run.Driver.GetRunResult().GeneratedTrees.Single(t => t.FilePath.EndsWith("Plant.Pump.g.cs", StringComparison.Ordinal)).ToString();
        Assert.Contains("SiteId = source.GetGuid(1),", pump);
        Assert.Contains("ReferenceEntityId = \"Core.Site\"", pump);
    }

    [Fact]
    public void MissingModuleAttribute_KEEL007()
    {
        var run = GeneratorHarness.Run(GeneratorHarness.Compile("using Keel; [Entity] public partial class A { public Guid Id { get; set; } }"));
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("KEEL007", diagnostic.Id);
        Assert.Empty(run.Driver.GetRunResult().GeneratedTrees);
    }

    [Fact]
    public void InvalidModuleName_KEEL006()
    {
        var run = GeneratorHarness.Run(GeneratorHarness.Compile("""[assembly: Keel.KeelModule("Bad Name")]"""));
        Assert.Contains(run.GeneratorDiagnostics, d => d.Id == "KEEL006");
    }

    [Fact]
    public void DependencyCycle_KEEL012()
    {
        // B is compiled first declaring a dependency on A; A depends on B: a cycle only the host can see.
        var b = GeneratorHarness.EmitModule("Mod.B", null, """[assembly: Keel.KeelModule("B", DependsOn = ["A"])]""");
        var a = GeneratorHarness.EmitModule("Mod.A", [b], """[assembly: Keel.KeelModule("A", DependsOn = ["B"])]""");
        var run = GeneratorHarness.Run(GeneratorHarness.CompileAs("Host", [a, b], "[assembly: Keel.KeelHost]"), new HostGenerator());
        Assert.Contains(run.GeneratorDiagnostics, d => d.Id == "KEEL012" && d.GetMessage().Contains("A, B"));
    }

    [Fact]
    public void MissingDependency_KEEL013()
    {
        var a = GeneratorHarness.EmitModule("Mod.A", null, """[assembly: Keel.KeelModule("A", DependsOn = ["Ghost"])]""");
        var run = GeneratorHarness.Run(GeneratorHarness.CompileAs("Host", [a], "[assembly: Keel.KeelHost]"), new HostGenerator());
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("KEEL013", diagnostic.Id);
        Assert.Contains("Ghost", diagnostic.GetMessage());
    }

    [Fact]
    public void DuplicateModule_KEEL015()
    {
        var a1 = GeneratorHarness.EmitModule("Mod.A1", null, """[assembly: Keel.KeelModule("A")]""");
        var a2 = GeneratorHarness.EmitModule("Mod.A2", null, """[assembly: Keel.KeelModule("A")]""");
        var run = GeneratorHarness.Run(GeneratorHarness.CompileAs("Host", [a1, a2], "[assembly: Keel.KeelHost]"), new HostGenerator());
        Assert.Contains(run.GeneratorDiagnostics, d => d.Id == "KEEL015");
    }

    [Fact]
    public void ValidModel_HasNoDiagnostics()
    {
        var run = GeneratorHarness.Run(GeneratorHarness.Compile(TestSources.InventoryModule, TestSources.Category,
            TestSources.Order, TestSources.Reading, TestSources.Roles, "[assembly: Keel.KeelHost]"));
        run.AssertNoErrors();
        Assert.Empty(run.GeneratorDiagnostics);
        // A host that is itself a module lists its own (same-compilation) manifest.
        Assert.Contains(run.Driver.GetRunResult().GeneratedTrees,
            t => t.ToString().Contains("new global::TestModule.InventoryModuleManifest()"));
    }
}
