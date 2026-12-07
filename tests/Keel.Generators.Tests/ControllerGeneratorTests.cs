using Keel.Data;
using Sample.Inventory;

namespace Keel.Generators.Tests;

/// <summary>
/// XAF-style controllers: global logic registration, interface logic / actions expanded per implementing entity at compile time,
/// app actions, the generated single-member Assign, and KEEL064–KEEL067.
/// </summary>
public sealed class ControllerGeneratorTests
{
    private const string Module = """[assembly: Keel.KeelModule("Test")]""";
    private const string Usings = "using System.Threading.Tasks;\nusing Keel;\nusing Keel.Data;\nusing Keel.Logic;\nusing Keel.Metadata;\nusing Keel.Security;\n";

    private const string Model = """
        public interface ILockable { bool Locked { get; set; } }
        [EntityBase] public abstract class Stamped { public Guid Id { get; set; } public DateTimeOffset? ModifiedAt { get; set; } }
        [Entity] public partial class A : ILockable { public Guid Id { get; set; } public bool Locked { get; set; } }
        [Entity] public partial class B : Stamped, ILockable { public bool Locked { get; set; } public string Name { get; set; } = ""; }
        [Entity] public partial class C { public Guid Id { get; set; } }
        """;

    private static RunOutput Run(params string[] sources) =>
        GeneratorHarness.Run(GeneratorHarness.Compile([Module, .. sources.Select(s => Usings + s)]));

    private static string Manifest(RunOutput run) =>
        run.Driver.GetRunResult().GeneratedTrees.Select(t => t.ToString()).Single(t => t.Contains("TestModuleManifest : "));

    [Fact]
    public void InterfaceLogicAndActions_AreExpandedPerImplementingEntity_AppActionsAndGlobalLogicRegistered()
    {
        var run = Run(Model, """
            public sealed class LockLogic : InterfaceLogic<ILockable> { }
            public sealed class StampLogic : InterfaceLogic<Stamped> { }
            public sealed class Everywhere : GlobalLogic { public override int Order => 5; }
            public sealed class LockActions : InterfaceActions<ILockable>
            {
                [Action(Selection = Selection.Multiple, TargetCriteria = "{\"field\":\"Locked\",\"op\":\"eq\",\"value\":false}")]
                public ValueTask Lock(ActionContext<ILockable> c) { foreach (var t in c.Targets) t.Locked = true; return default; }
            }
            [ParametersObject] public partial class P { public int Days { get; set; } = 7; }
            public sealed class Ops : AppActions
            {
                [Action(Caption = "Recalculate")] public ValueTask Recalc(AppActionContext c, P p) { c.Message = "ok"; return default; }
                [Action] public Task Ping(AppActionContext c) => Task.CompletedTask;
            }
            """);
        run.AssertNoErrors();
        Assert.Empty(run.GeneratorDiagnostics);
        var manifest = Manifest(run);
        Assert.Contains("new global::Keel.Logic.BoundLogic(new global::LockLogic(), \"Test.A\"),", manifest);
        Assert.Contains("new global::Keel.Logic.BoundLogic(new global::LockLogic(), \"Test.B\"),", manifest);
        Assert.DoesNotContain("\"Test.C\"),", manifest);
        // [EntityBase] target: only the deriving entity.
        Assert.Contains("new global::Keel.Logic.BoundLogic(new global::StampLogic(), \"Test.B\"),", manifest);
        Assert.DoesNotContain("new global::Keel.Logic.BoundLogic(new global::StampLogic(), \"Test.A\")", manifest);
        Assert.Contains("GlobalLogic { get; } =", manifest);
        Assert.Contains("new global::Everywhere(),", manifest);
        foreach (var id in new[] { "Test.A.Lock", "Test.B.Lock" }) Assert.Contains($"Id = \"{id}\",", manifest);
        Assert.Equal(2, CountOf(manifest, "Group = \"Test.*.Lock\","));
        Assert.Contains("DeclaredFor = \"ILockable\",", manifest);
        Assert.Contains("new global::Keel.Logic.ActionContext<global::ILockable>(invocation)", manifest);
        Assert.Contains("AppActions { get; } =", manifest);
        Assert.Contains("Id = \"Test.App.Recalc\",", manifest);
        Assert.Contains("Id = \"Test.App.Ping\",", manifest);
        Assert.Contains("EntityId = \"\",", manifest);
        Assert.Contains("Selection = global::Keel.Selection.None,", manifest);
        Assert.Contains("new global::Ops().Recalc(new global::Keel.Logic.AppActionContext(invocation), (global::P)parameter!)", manifest);
    }

    private static int CountOf(string text, string value)
    {
        var count = 0;
        for (var i = text.IndexOf(value, StringComparison.Ordinal); i >= 0; i = text.IndexOf(value, i + value.Length, StringComparison.Ordinal)) count++;
        return count;
    }

    public static TheoryData<string, string> Cases => new()
    {
        // KEEL064: nobody implements the target.
        { "KEEL064", Model + "public interface IUnused { } public sealed class L : InterfaceLogic<IUnused> { }" },
        { "KEEL064", Model + "public interface IUnused { } public sealed class X : InterfaceActions<IUnused> { [Action] public ValueTask Go(ActionContext<IUnused> c) => default; }" },
        // KEEL065: T is an entity, or a plain class.
        { "KEEL065", Model + "public sealed class L : InterfaceLogic<A> { }" },
        { "KEEL065", Model + "public class Plain { } public sealed class L : InterfaceLogic<Plain> { }" },
        { "KEEL065", Model + "public sealed class X : InterfaceActions<C> { [Action] public ValueTask Go(ActionContext<C> c) => default; }" },
        // KEEL066: an expanded id collides with an entity action or with another interface's method.
        { "KEEL066", Model + "public sealed class X : InterfaceActions<ILockable> { [Action] public ValueTask Go(ActionContext<ILockable> c) => default; } public sealed class Y : EntityActions<A> { [Action] public ValueTask Go(ActionContext<A> c) => default; }" },
        { "KEEL066", Model + "public interface IOther { } public partial class A : IOther { } public sealed class X : InterfaceActions<ILockable> { [Action] public ValueTask Go(ActionContext<ILockable> c) => default; } public sealed class Y : InterfaceActions<IOther> { [Action] public ValueTask Go(ActionContext<IOther> c) => default; }" },
        // KEEL067: app actions have no targets; an entity named App would share the id prefix.
        { "KEEL067", Model + "public sealed class X : AppActions { [Action(Selection = Selection.Multiple)] public ValueTask Go(AppActionContext c) => default; }" },
        { "KEEL067", Model + "public sealed class X : AppActions { [Action(Selection = Selection.None, TargetCriteria = \"{}\")] public ValueTask Go(AppActionContext c) => default; }" },
        { "KEEL067", Model + "public sealed class X : AppActions { [Action(RequiredOperation = Operations.Read)] public ValueTask Go(AppActionContext c) => default; }" },
        { "KEEL067", Model + "[Entity] public partial class App { public Guid Id { get; set; } } public sealed class X : AppActions { [Action] public ValueTask Go(AppActionContext c) => default; }" },
        // Shape problems reuse the existing logic / action diagnostics.
        { "KEEL016", Model + "public abstract class G : GlobalLogic { }" },
        { "KEEL016", Model + "public sealed class G : GlobalLogic { public G(int x) { } }" },
        { "KEEL017", Model + "public sealed class X : AppActions { [Action] public ValueTask Go(ActionContext<A> c) => default; }" },
        { "KEEL017", Model + "public sealed class X : InterfaceActions<ILockable> { [Action] public ValueTask Go(ActionContext<A> c) => default; }" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Reports(string id, string source)
    {
        var run = Run(source);
        Assert.Contains(id, run.GeneratorDiagnostics.Select(d => d.Id));
        Assert.All(run.GeneratorDiagnostics.Where(d => d.Id == id), d => Assert.NotEqual(Microsoft.CodeAnalysis.Location.None, d.Location));
    }

    [Fact]
    public void Assign_IsGenerated_InitOnlyMembersThrow()
    {
        var run = Run("[Entity] public partial class D { public Guid Id { get; set; } public string Code { get; init; } = \"\"; public int N { get; set; } }");
        run.AssertNoErrors();
        var d = run.Driver.GetRunResult().GeneratedTrees.Single(t => Path.GetFileName(t.FilePath) == "D.g.cs").ToString();
        Assert.Contains("void global::Keel.Data.IKeelEntityObject.Assign(int member, global::Keel.Data.IValueSource source)", d);
        Assert.Contains("case 2: this.N = source.GetInt32(2); break;", d);
        Assert.Contains("case 1: throw new global::System.NotSupportedException(\"Code is init-only.\");", d);
    }

    [Fact]
    public void EntityValues_GetAndSet_EveryKindThroughGeneratedAccessors()
    {
        var p = new Product { Name = "W", Sku = "S" };
        IKeelEntityObject o = p;
        Assert.Same(Product.Descriptor, o.Entity);
        var now = new DateTimeOffset(2026, 5, 6, 7, 8, 9, TimeSpan.FromHours(3));
        o.SetValue("UpdatedAt", now);
        o.SetValue("Price", 12.5m);
        o.SetValue("Stock", 7);
        o.SetValue("Status", ProductStatus.Discontinued);
        o.SetValue("ReleasedOn", new DateOnly(2026, 1, 2));
        o.SetValue("Attributes", """{"a":1}""");
        o.SetValue("CategoryId", null);
        Assert.Equal((now, 12.5m, 7, ProductStatus.Discontinued, new DateOnly(2026, 1, 2)), (p.UpdatedAt, p.Price, p.Stock, p.Status, p.ReleasedOn));
        Assert.Equal(1, p.Attributes!.Value.GetProperty("a").GetInt32());
        Assert.Null(p.CategoryId);
        Assert.Equal(2, o.GetValue("Status"));
        Assert.Equal("W", o.GetValue(Product.Descriptor.FindMember("Name")!));
        Assert.Equal(TimeSpan.Zero, ((DateTimeOffset)o.GetValue("UpdatedAt")!).Offset);

        Assert.Throws<ArgumentException>(() => o.SetValue("Price", "12"));          // wrong type
        Assert.Throws<ArgumentException>(() => o.SetValue("Stock", null));          // not nullable
        Assert.Throws<ArgumentException>(() => o.SetValue("Nope", 1));              // unknown member
        Assert.Throws<ArgumentException>(() => o.SetValue(Tool.Descriptor.FindMember("Locked")!, true)); // another entity's member

        var tool = new Tool { Name = "Hammer" };
        ((IKeelEntityObject)tool).SetValue("Locked", true);
        Assert.True(tool.Locked);
    }
}
