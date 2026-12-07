using Microsoft.CodeAnalysis;

namespace Keel.Generators.Tests;

/// <summary>[TimeZone], [WorkCalendar] and [BusinessZone]: the emitted paths (self, declared, containment, telemetry scope) and KEEL071–074.</summary>
public sealed class BusinessZoneGeneratorTests
{
    private const string Module = """[assembly: Keel.KeelModule("Test")]""";
    private const string Id = "public Guid Id { get; set; } ";
    private const string Site = "[Entity] public partial class Site { " + Id + "[TimeZone] public string? Zone { get; set; } [WorkCalendar] public string? Calendar { get; set; } } ";

    private const string Plant = """
        using Keel;

        namespace Demo.Plant;

        [Entity]
        public partial class Site
        {
            public Guid Id { get; set; }
            [TimeZone] public string? Zone { get; set; }
            [WorkCalendar] public string? Calendar { get; set; }
        }

        [Entity]
        public partial class Line
        {
            public Guid Id { get; set; }
            [Reference<Site>(Containment = true)] public Guid SiteId { get; set; }
        }

        [Entity]
        public partial class Machine
        {
            public Guid Id { get; set; }
            [Reference<Line>(Containment = true)] public Guid LineId { get; set; }
            [Reference<Site>] public Guid? OwnerId { get; set; }
        }

        [Entity, BusinessZone("Owner.Zone")]
        public partial class Asset
        {
            public Guid Id { get; set; }
            [Reference<Site>] public Guid OwnerId { get; set; }
        }

        [Telemetry(nameof(At)), BusinessZone(Scope = nameof(MachineId), ScopeEntity = typeof(Machine))]
        [Alarm("Hot", AlarmCondition.Above, Member = nameof(Value), High = 1, Scope = nameof(MachineId), ScopeEntity = typeof(Machine),
            Calendar = AlarmCalendar.WorkingTime, Shifts = ["Early"])]
        public partial class Reading
        {
            public Guid MachineId { get; set; }
            public double Value { get; set; }
            public DateTimeOffset At { get; set; }
        }
        """;

    private static string Generated(GeneratorDriver driver, string name) =>
        driver.GetRunResult().GeneratedTrees.Single(t => t.FilePath.EndsWith($"Demo.Plant.{name}.g.cs", StringComparison.Ordinal)).ToString();

    [Fact]
    public void ValidModel_EmitsEveryPathKind()
    {
        var run = GeneratorHarness.Run(GeneratorHarness.Compile(Module, Plant));
        run.AssertNoErrors();
        Assert.Empty(run.GeneratorDiagnostics);
        var site = Generated(run.Driver, "Site");
        Assert.Contains("BusinessZoneSource.Self, Steps = [], ZoneEntityId = \"Test.Site\", ZoneMember = \"Zone\"", site);
        Assert.Contains("TimeZone = true,", site);
        Assert.Contains("WorkCalendar = true,", site);
        // Nearest containment wins; the non-containment OwnerId is not followed.
        Assert.Contains("Path = \"Line.Site.Zone\", Source = global::Keel.Metadata.BusinessZoneSource.Containment, Steps = [\"LineId\", \"SiteId\"]",
            Generated(run.Driver, "Machine"));
        Assert.Contains("Path = \"Owner.Zone\", Source = global::Keel.Metadata.BusinessZoneSource.Declared, Steps = [\"OwnerId\"]",
            Generated(run.Driver, "Asset"));
        var reading = Generated(run.Driver, "Reading");
        Assert.Contains("BusinessZoneSource.Scope", reading);
        Assert.Contains("ScopeMember = \"MachineId\", ScopeEntityId = \"Test.Machine\"", reading);
        Assert.Contains("Calendar = global::Keel.AlarmCalendar.WorkingTime", reading);
        Assert.Contains("Shifts = [\"Early\"]", reading);
    }

    public static TheoryData<string, string> Cases => new()
    {
        // KEEL071: the declared path does not resolve.
        { "KEEL071", Site + "[Entity, BusinessZone(\"Nope.Zone\")] public partial class A { " + Id + "[Reference<Site>] public Guid SiteId { get; set; } }" },
        { "KEEL071", Site + "[Entity, BusinessZone(\"Site.Missing\")] public partial class A { " + Id + "[Reference<Site>] public Guid SiteId { get; set; } }" },
        { "KEEL071", Site + "[Entity, BusinessZone(\"\")] public partial class A { " + Id + "}" },
        // KEEL072: not a zone member, a [TimeZone] that is not a string, telemetry scope without a zone.
        { "KEEL072", Site + "[Entity, BusinessZone(\"Site.Calendar\")] public partial class A { " + Id + "[Reference<Site>] public Guid SiteId { get; set; } }" },
        { "KEEL072", "[Entity] public partial class A { " + Id + "[TimeZone] public int Zone { get; set; } }" },
        { "KEEL072", "[Entity] public partial class A { " + Id + "[TimeZone, WorkCalendar] public string? Zone { get; set; } }" },
        { "KEEL072", "[Entity] public partial class M { " + Id + "} [Telemetry(\"At\"), BusinessZone(Scope = \"MId\", ScopeEntity = typeof(M))] public partial class R { public Guid MId { get; set; } public DateTimeOffset At { get; set; } }" },
        // KEEL073: a path back to where it started.
        { "KEEL073", "[Entity, BusinessZone(\"B.A.Zone\")] public partial class A { " + Id + "[TimeZone] public string? Zone2 { get; set; } [Reference<B>] public Guid BId { get; set; } } [Entity] public partial class B { " + Id + "[Reference<A>] public Guid AId { get; set; } }" },
        { "KEEL073", "[Entity] public partial class A { " + Id + "[Reference<B>(Containment = true)] public Guid BId { get; set; } } [Entity] public partial class B { " + Id + "[Reference<A>(Containment = true)] public Guid AId { get; set; } }" },
        // KEEL074: two zones on one entity, or two different zone entities at the same containment depth.
        { "KEEL074", "[Entity] public partial class A { " + Id + "[TimeZone] public string? Z1 { get; set; } [TimeZone] public string? Z2 { get; set; } }" },
        { "KEEL074", Site + "[Entity] public partial class Region { " + Id + "[TimeZone] public string? Zone { get; set; } } [Entity] public partial class A { " + Id + "[Reference<Site>(Containment = true)] public Guid SiteId { get; set; } [Reference<Region>(Containment = true)] public Guid RegionId { get; set; } }" },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Reports(string id, string source)
    {
        var run = GeneratorHarness.Run(GeneratorHarness.Compile(Module, "using Keel;\n" + source));
        Assert.Contains(id, run.GeneratorDiagnostics.Select(d => d.Id));
        Assert.All(run.GeneratorDiagnostics.Where(d => d.Id == id), d =>
        {
            Assert.Equal(DiagnosticSeverity.Error, d.Severity);
            Assert.NotEqual(Location.None, d.Location);
        });
    }

    [Fact]
    public void AlarmCalendarLimits_NeedTelemetryWithAZone()
    {
        var source = "using Keel;\n[Entity] public partial class M { " + Id + "} [Telemetry(\"At\"), Alarm(\"X\", AlarmCondition.Above, Member = \"V\", High = 1, " +
            "Scope = \"MId\", ScopeEntity = typeof(M), Calendar = AlarmCalendar.WorkingTime)] public partial class R { public Guid MId { get; set; } " +
            "public double V { get; set; } public DateTimeOffset At { get; set; } }";
        Assert.Contains("KEEL072", GeneratorHarness.Run(GeneratorHarness.Compile(Module, source)).GeneratorDiagnostics.Select(d => d.Id));
    }
}
