using System.Buffers;
using DemoCenter.Host;
using DemoCenter.Module;
using Keel.Data.ClickHouse;
using Keel.Runtime.Query;
using Keel.Runtime.Security;
using Microsoft.Extensions.Configuration;

namespace DemoCenter.Tests;

/// <summary>The Development telemetry simulator : its batches pass ingest validation, and it is off unless
/// switched on (the e2e suite asserts seeded counts and alarms).</summary>
public sealed class TelemetrySimulatorTests
{
    [Fact]
    public void Batches_PassIngestValidation_OneRowPerMachineAndSignal()
    {
        var registry = new Keel.Metadata.ModelRegistry(Keel.Generated.KeelModules.All);
        var simulator = new TelemetrySimulator(null!, Microsoft.Extensions.Logging.Abstractions.NullLogger<TelemetrySimulator>.Instance, TimeSpan.FromSeconds(1));
        var now = DateTimeOffset.UtcNow;
        var entity = registry.Find(MachineSignal.EntityId)!;
        var permissions = SystemPermissions.For(registry).For(entity);
        var rows = TelemetryIngest.Encode(simulator.Batch(now).Span, entity, permissions, new CriteriaContext(Guid.Empty, DemoTenants.Acme, now),
            new ArrayBufferWriter<byte>());
        Assert.Equal(MachineSignals.Machines.Length * MachineSignals.Names.Length, rows);
    }

    [Fact]
    public void IsOff_UnlessEnabled_AndOnlyInDevelopment()
    {
        var settings = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(Catalog.Root, "samples", "DemoCenter.Host", "appsettings.Development.json"))
            .AddJsonFile(Path.Combine(Catalog.Root, "samples", "DemoCenter.Host", "appsettings.json")).Build();
        Assert.Null(settings[TelemetrySimulator.EnabledKey]);
        var launch = File.ReadAllText(Path.Combine(Catalog.Root, "samples", "DemoCenter.Host", "Properties", "launchSettings.json"));
        Assert.Contains("\"Keel__Demo__TelemetrySimulator__Enabled\": \"true\"", launch);
    }
}
