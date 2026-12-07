namespace Keel.Generators.Tests;

/// <summary>Verify snapshots of the generated sources (see Snapshots/*.verified.*).</summary>
public sealed class SnapshotTests
{
    [Fact]
    public Task Entity()
    {
        var compilation = GeneratorHarness.Compile(TestSources.InventoryModule, TestSources.Category, TestSources.Order);
        GeneratorHarness.Run(compilation).AssertNoErrors();
        var run = GeneratorHarness.Run(compilation, new EntityGenerator());
        return Verify(run.Driver).UseDirectory("Snapshots");
    }

    [Fact]
    public Task Collections()
    {
        var compilation = GeneratorHarness.Compile(TestSources.InventoryModule, TestSources.Category, TestSources.Collections);
        GeneratorHarness.Run(compilation).AssertNoErrors();
        var run = GeneratorHarness.Run(compilation, new EntityGenerator());
        return Verify(run.Driver).UseDirectory("Snapshots");
    }

    [Fact]
    public Task InheritedMembers()
    {
        var compilation = GeneratorHarness.Compile(TestSources.InventoryModule, TestSources.Category, TestSources.Inherited);
        GeneratorHarness.Run(compilation).AssertNoErrors();
        var run = GeneratorHarness.Run(compilation, new EntityGenerator());
        return Verify(run.Driver).UseDirectory("Snapshots");
    }

    [Fact]
    public Task TelemetryEntity()
    {
        var compilation = GeneratorHarness.Compile(TestSources.InventoryModule, TestSources.Reading);
        GeneratorHarness.Run(compilation).AssertNoErrors();
        var run = GeneratorHarness.Run(compilation, new EntityGenerator());
        return Verify(run.Driver).UseDirectory("Snapshots");
    }

    [Fact]
    public Task ModuleManifest()
    {
        var compilation = GeneratorHarness.CompileAs("Demo.Inventory", null,
            """[assembly: Keel.KeelModule("Inventory", DependsOn = ["Core"])]""",
            TestSources.Category, TestSources.Order, TestSources.Reading, TestSources.Roles);
        GeneratorHarness.Run(compilation).AssertNoErrors();
        var run = GeneratorHarness.Run(compilation, new ModuleGenerator());
        return Verify(run.Driver).UseDirectory("Snapshots");
    }

    [Fact]
    public Task LogicManifest()
    {
        var compilation = GeneratorHarness.CompileAs("Demo.Inventory", null, TestSources.InventoryModule,
            TestSources.Category, TestSources.Order, TestSources.Logic);
        GeneratorHarness.Run(compilation).AssertNoErrors();
        var run = GeneratorHarness.Run(compilation, new ModuleGenerator());
        return Verify(run.Driver).UseDirectory("Snapshots");
    }

    [Fact]
    public Task ViewsManifest()
    {
        var compilation = GeneratorHarness.CompileAs("Demo.Inventory", null, TestSources.InventoryModule,
            TestSources.Category, TestSources.Order, TestSources.Views);
        GeneratorHarness.Run(compilation).AssertNoErrors();
        var run = GeneratorHarness.Run(compilation, new ModuleGenerator());
        return Verify(run.Driver).UseDirectory("Snapshots");
    }

    [Fact]
    public Task StateMachineManifest()
    {
        var compilation = GeneratorHarness.CompileAs("Demo.Inventory", null, TestSources.InventoryModule,
            TestSources.Category, TestSources.Order, TestSources.StateMachine);
        GeneratorHarness.Run(compilation).AssertNoErrors();
        var run = GeneratorHarness.Run(compilation, new ModuleGenerator());
        return Verify(run.Driver).UseDirectory("Snapshots");
    }

    [Fact]
    public Task Appearance()
    {
        var compilation = GeneratorHarness.Compile(TestSources.InventoryModule, TestSources.Appearance);
        GeneratorHarness.Run(compilation).AssertNoErrors();
        var run = GeneratorHarness.Run(compilation, new EntityGenerator());
        return Verify(run.Driver).UseDirectory("Snapshots");
    }

    [Fact]
    public Task ParametersObject()
    {
        var compilation = GeneratorHarness.Compile(TestSources.InventoryModule, TestSources.Category, TestSources.Order, TestSources.Logic);
        GeneratorHarness.Run(compilation).AssertNoErrors();
        var run = GeneratorHarness.Run(compilation, new EntityGenerator());
        return Verify(run.Driver).UseDirectory("Snapshots");
    }

    [Fact]
    public Task HostRegistry()
    {
        var core = GeneratorHarness.EmitModule("Demo.Core", null, """[assembly: Keel.KeelModule("Core")]""");
        var inventory = GeneratorHarness.EmitModule("Demo.Inventory", [core],
            """[assembly: Keel.KeelModule("Inventory", DependsOn = ["Core"])]""", TestSources.Category);
        var audit = GeneratorHarness.EmitModule("Demo.Audit", [core, inventory],
            """[assembly: Keel.KeelModule("Audit", DependsOn = ["Inventory", "Core"])]""");

        // References deliberately listed out of dependency order.
        var host = GeneratorHarness.CompileAs("Demo.Host", [audit, inventory, core], "[assembly: Keel.KeelHost]");
        var run = GeneratorHarness.Run(host, new HostGenerator());
        run.AssertNoErrors();
        return Verify(run.Driver).UseDirectory("Snapshots");
    }
}
